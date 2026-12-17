using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Parrot.Web.Features.Dashboard.Knowledge;
using Parrot.Web.Services;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// What the business's AI knows, from the AI service (/api/v1/business-knowledge) on the phone's sign-in: the web's
/// OmniKnowledgeMemory for the phone (designer, 7 December 2026: "look into the business knowledge and connect it").
/// Published items are what the AI knows; pending cards are the things to check (found details, customer questions,
/// disagreements). The owner tells it things, rewrites a section, decides the cards, and adds a link or files to read
/// (a file is stored by the main API, api/knowledge/files, then handed to the AI service to read). Only against the
/// production backend, as the agents: a test sign-in never reaches the AI service.
/// </summary>
public sealed class ApiMobileKnowledge(MobileApiSession api, HttpClient omni) : IKnowledgeMemory
{
    private static readonly Uri Address = new("https://api.omni.irechargetech.com/");
    private static readonly HttpClient Calls = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(20) };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private const string Root = "api/v1/business-knowledge";

    public ApiMobileKnowledge(MobileApiSession api) : this(api, Calls) { }

    // Published items as last listed, so Undo can write back what an addition replaced (a replaced item is retired).
    private Dictionary<string, Item> _listed = [];
    private readonly Dictionary<string, List<Item>> _replacedBy = [];
    // Each pending card's section and type, from the last list: a decision answers with an item id, not the section.
    private readonly Dictionary<string, (string? Section, string Type)> _cardMeta = [];

    // The service's ten sections, named as the web's Knowledge names them; the topic picks the icon.
    private static readonly Dictionary<string, (string Label, KnowledgeTopic Topic)> Sections = new()
    {
        ["about"] = ("About the business", KnowledgeTopic.Products),
        ["products"] = ("Products", KnowledgeTopic.Products),
        ["prices_offers"] = ("Prices and offers", KnowledgeTopic.Prices),
        ["delivery"] = ("Delivery", KnowledgeTopic.Delivery),
        ["payment"] = ("Payment", KnowledgeTopic.Payment),
        ["hours_contact"] = ("Hours and contact", KnowledgeTopic.Hours),
        ["returns"] = ("Returns", KnowledgeTopic.Returns),
        ["product_care"] = ("Product care", KnowledgeTopic.Notes),
        ["handover"] = ("Handing over", KnowledgeTopic.Handover),
        ["other"] = ("Other", KnowledgeTopic.Notes),
    };

    // Said by the owner: there's no "found on" to show.
    private static readonly HashSet<string> OwnOrigins = ["manual", "owner_input", "test_chat"];

    public bool Available => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl);
    public bool CanEdit => true;
    public bool CanReview => true;
    public bool CanReadLinks => true;
    public bool ReadLinkIsAsync => true;
    public bool CanReadFiles => true;
    public bool ReadFilesIsAsync => true;

    // ── Reading ─────────────────────────────────────────────────────────────

    // What the AI knows, kept per account (designer, 7 December 2026: it took 6.9 seconds to open): read when the app
    // opens, shown at once, read again quietly after 30 seconds, and dropped by any change made here.
    private static readonly TimeSpan KeptFresh = TimeSpan.FromSeconds(30), KeptFor = TimeSpan.FromMinutes(10);
    private (string Account, DateTimeOffset At, KnowledgeSnapshot Snapshot)? _kept;
    private Task<KnowledgeSnapshot>? _reading;

    /// <summary>Read ahead when the app opens, so Knowledge opens with it there.</summary>
    public Task WarmAsync() => Available && api.Current is not null ? ListAsync() : Task.CompletedTask;

    public async Task<KnowledgeSnapshot> ListAsync(CancellationToken cancellationToken = default)
    {
        var account = api.Current?.Account ?? "";
        if (_kept is { } kept && kept.Account == account && DateTimeOffset.UtcNow - kept.At < KeptFor)
        {
            if (DateTimeOffset.UtcNow - kept.At > KeptFresh) _ = ReadSharedAsync(account);
            return kept.Snapshot;
        }
        return await ReadSharedAsync(account).WaitAsync(cancellationToken);
    }

    // One read at a time, shared by the warm-up and the screen; not cancelled by a screen that closes.
    private Task<KnowledgeSnapshot> ReadSharedAsync(string account)
    {
        if (_reading is { IsCompleted: false } reading) return reading;
        return _reading = ReadAsync(account);
    }

    private async Task<KnowledgeSnapshot> ReadAsync(string account)
    {
        var snapshot = await ReadAllAsync(CancellationToken.None);
        if ((api.Current?.Account ?? "") == account) _kept = (account, DateTimeOffset.UtcNow, snapshot);
        return snapshot;
    }

    private async Task<KnowledgeSnapshot> ReadAllAsync(CancellationToken cancellationToken)
    {
        var itemsRead = ListAllAsync<Item>($"{Root}/items", cancellationToken);
        var cardsRead = ListAllAsync<Card>($"{Root}/review", cancellationToken);
        List<Item> items = await itemsRead;
        List<Card> cards = await cardsRead;
        _listed = items.ToDictionary(item => item.Id);
        _cardMeta.Clear();
        foreach (Card card in cards) _cardMeta[card.Id] = (card.Section, card.Type);

        List<KnowledgeFact> facts = [.. items.Select(ToKnown)];
        facts.AddRange(cards.Where(card => card.Type == "found_detail").Select(ToConfirm));
        List<KnowledgeQuestion> questions = [.. cards.Where(card => card.Type is "customer_question" or "gap_ask").Select(ToQuestion)];
        List<KnowledgeConflict> conflicts = [.. cards.Where(card => card.Type == "disagreement").Select(ToConflict)];
        return new KnowledgeSnapshot(facts, questions, conflicts);
    }

    private static KnowledgeFact ToKnown(Item item)
    {
        (string label, KnowledgeTopic topic) = SectionOf(item.Section);
        return new KnowledgeFact(item.Id, topic, item.Text, FactState.Known, FoundOn(item.Sources), item.UpdatedAt ?? item.CreatedAt ?? DateTimeOffset.UtcNow, label);
    }

    private static KnowledgeFact ToConfirm(Card card)
    {
        (string label, KnowledgeTopic topic) = card.Section is null ? ("", KnowledgeTopic.Notes) : SectionOf(card.Section);
        return new KnowledgeFact(card.Id, topic, card.Text ?? "", FactState.ToConfirm, FoundOn(card.Sources), card.CreatedAt ?? DateTimeOffset.UtcNow, label);
    }

    private static KnowledgeQuestion ToQuestion(Card card) =>
        new(card.Id, card.Question ?? "", card.AskedCount, card.LastAskedAt ?? card.CreatedAt ?? DateTimeOffset.UtcNow, card.Channels?.FirstOrDefault() ?? "");

    private static KnowledgeConflict ToConflict(Card card) =>
        new(card.Id, SectionOf(card.Section).Topic, card.Question ?? "", [.. (card.Options ?? []).Select(option => new KnowledgeClaim(option.Text, option.Source?.Label ?? ""))]);

    private static (string Label, KnowledgeTopic Topic) SectionOf(string? key) =>
        key is not null && Sections.TryGetValue(key, out var section) ? section : Sections["other"];

    private static string? FoundOn(List<Source>? sources) =>
        sources?.FirstOrDefault() is { } source && !OwnOrigins.Contains(source.Origin ?? "") ? source.Label : null;

    // ── Telling it something, and rewriting a section ─────────────────────

    /// <summary>Each statement goes on its own, so the service files "We deliver in Lagos. Pay by transfer." under two sections.</summary>
    public async Task<IReadOnlyList<KnowledgeFact>> AddAsync(string text, KnowledgeTopic? topic = null, CancellationToken cancellationToken = default)
    {
        string? section = topic is { } given ? SectionFor(given) : null;
        List<KnowledgeFact> saved = [];
        foreach (string line in Statements(text))
        {
            Added added = await WriteAsync(null, () => SendAsync<Added>(HttpMethod.Post, $"{Root}/items", new NewItem(line, section), null, cancellationToken));
            List<Item> replaced = [.. (added.Replaced ?? []).Select(id => _listed.GetValueOrDefault(id)).OfType<Item>()];
            foreach (Item item in added.Items) _replacedBy[item.Id] = replaced;
            saved.AddRange(added.Items.Select(ToKnown));
        }
        return saved;
    }

    public async Task UndoAddAsync(IReadOnlyList<KnowledgeFact> saved, CancellationToken cancellationToken = default)
    {
        foreach (KnowledgeFact fact in saved)
        {
            await DeleteAsync(fact.Id, cancellationToken);
            if (!_replacedBy.Remove(fact.Id, out List<Item>? replaced)) continue;
            foreach (Item item in replaced)
                await WriteAsync(null, () => SendAsync<Added>(HttpMethod.Post, $"{Root}/items", new NewItem(item.Text, item.Section), null, cancellationToken));
        }
    }

    /// <summary>A pending card is rejected; anything else is retired. Already gone counts as done.</summary>
    public async Task DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (_cardMeta.ContainsKey(id))
        {
            try { await SendAsync<DecisionResult>(HttpMethod.Post, $"{Root}/review/{Uri.EscapeDataString(id)}/decision", new Decision("reject"), null, cancellationToken); }
            catch (KnowledgeServiceException refused) when (refused.Code is "REVIEW_ITEM_NOT_FOUND" or "ALREADY_DECIDED") { }
            return;
        }
        try { await WriteAsync(null, async () => { await SendAsync<JsonElement?>(HttpMethod.Delete, $"{Root}/items/{Uri.EscapeDataString(id)}", null, null, cancellationToken); return true; }); }
        catch (KnowledgeServiceException refused) when (refused.Code == "ITEM_NOT_FOUND") { }
    }

    public async Task<KnowledgeSectionDraft> OpenSectionAsync(string label, CancellationToken cancellationToken = default)
    {
        string key = KeyOf(label);
        Section section = await WriteAsync(label, () => SendAsync<Section>(HttpMethod.Get, $"{Root}/sections/{key}", null, null, cancellationToken));
        // The service sends up to 200 details: rewriting a longer section from here would remove the rest.
        if (section.ItemCount > section.Items.Count) throw new KnowledgeSaveRefusedException($"{label} holds more details than can be edited here at once.");
        return new KnowledgeSectionDraft(label, [.. section.Items.Select(item => new KnowledgeLine(item.Id, item.Text.Trim(), item.Kind is null or "knowledge"))], section.Version);
    }

    /// <summary>Rewritten in one go against the version opened, so someone else's change in between is refused, not overwritten.</summary>
    public async Task SaveSectionAsync(KnowledgeSectionDraft opened, string text, CancellationToken cancellationToken = default)
    {
        string key = KeyOf(opened.Label);
        IReadOnlyList<string> lines = KnowledgeSectionDraft.Split(text);
        HashSet<string> others = [.. opened.Lines.Where(line => !line.Rewritable).Select(line => line.Text)];
        List<string> statements = [.. lines.Where(line => !others.Contains(line))];
        List<KnowledgeLine> removed = [.. opened.Lines.Where(line => !line.Rewritable && !lines.Contains(line.Text))];
        if (statements.Count > 0)
            await WriteAsync(opened.Label, () => SendAsync<JsonElement?>(HttpMethod.Put, $"{Root}/sections/{key}", new SectionText(string.Join("\n", statements)), opened.Version, cancellationToken));
        else removed.AddRange(opened.Lines.Where(line => line.Rewritable)); // The service takes no empty rewrite.
        foreach (KnowledgeLine line in removed) await DeleteAsync(line.Id, cancellationToken);
    }

    // ── The things to check ────────────────────────────────────────────────

    public async Task<KnowledgeFact> ConfirmAsync(string id, CancellationToken cancellationToken = default) =>
        FactFromCard(id, await DecideAsync(id, new Decision("approve"), cancellationToken));

    public async Task<KnowledgeFact> UpdateAsync(string id, string text, CancellationToken cancellationToken = default) =>
        FactFromCard(id, await DecideAsync(id, new Decision("edit", text), cancellationToken));

    public async Task<IReadOnlyList<KnowledgeFact>> AnswerAsync(string questionId, string answer, CancellationToken cancellationToken = default) =>
        [FactFromCard(questionId, await DecideAsync(questionId, new Decision("answer", answer), cancellationToken))];

    public Task DismissAsync(string questionId, CancellationToken cancellationToken = default) =>
        DecideAsync(questionId, new Decision("leave_to_team"), cancellationToken);

    public async Task<KnowledgeFact> ResolveAsync(string conflictId, string text, CancellationToken cancellationToken = default) =>
        FactFromCard(conflictId, await DecideAsync(conflictId, new Decision("write", text), cancellationToken));

    private Task<DecisionResult> DecideAsync(string id, Decision decision, CancellationToken cancellationToken) =>
        WriteAsync(null, () => SendAsync<DecisionResult>(HttpMethod.Post, $"{Root}/review/{Uri.EscapeDataString(id)}/decision", decision, null, cancellationToken));

    // Undoing a decision needs its decision id, which the screens don't keep yet (as on the web).
    public Task<KnowledgeFact> MoveAsync(string id, string label, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RestoreAsync(KnowledgeFact fact, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    // ── A link to read ─────────────────────────────────────────────────────

    /// <summary>Queued for the service to read in the background (202): what it finds comes back as things to check.</summary>
    public async Task<IReadOnlyList<KnowledgeFact>> ReadWebsiteAsync(string url, CancellationToken cancellationToken = default)
    {
        await WriteAsync(null, () => SendAsync<JsonElement?>(HttpMethod.Post, $"{Root}/links", new LinkRequest([url]), null, cancellationToken));
        return [];
    }

    // ── Files to read ──────────────────────────────────────────────────────

    /// <summary>The upload's own limit (the main API's): 10 MB a file.</summary>
    public const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>
    /// Each file is stored by the main API (api/knowledge/files), then all of them are queued with the AI service to read
    /// in the background (202, as the web's): what it finds comes back as things to check.
    /// </summary>
    public async Task ReadFilesAsync(IReadOnlyList<(string Name, string ContentType, byte[] Content)> files, CancellationToken cancellationToken = default)
    {
        List<IntroFile> stored = [];
        foreach (var file in files) stored.Add(await WriteAsync(null, () => UploadAsync(file.Name, file.ContentType, file.Content, cancellationToken)));
        if (stored.Count > 0) await WriteAsync(null, () => SendAsync<JsonElement?>(HttpMethod.Post, $"{Root}/intro", new IntroRequest(stored), null, cancellationToken));
    }

    private async Task<IntroFile> UploadAsync(string name, string contentType, byte[] content, CancellationToken cancellationToken)
    {
        if (content.LongLength is 0 or > MaxFileBytes) throw new KnowledgeSaveRefusedException($"{name} needs to be under 10 MB.");
        MobileApiSessionData session = await SessionAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/knowledge/files");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = MediaTypeHeaderValue.TryParse(contentType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
        request.Content = new MultipartFormDataContent { { part, "file", name } };
        using var response = await api.Http.SafeSendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode) throw await FailureAsync(response, cancellationToken);
        var stored = await response.Content.ReadFromJsonAsync<StoredFile>(cancellationToken: cancellationToken) ?? throw new JsonException("The upload sent no file id.");
        return new IntroFile(stored.FileId, stored.FileName, stored.ContentType, stored.SizeBytes);
    }

    // ── The service ─────────────────────────────────────────────────────────

    private async Task<MobileApiSessionData> SessionAsync(CancellationToken cancellationToken)
    {
        if (api.Current is { CanRenew: true } now && now.Expiry - DateTimeOffset.UtcNow <= MobileApiSession.RenewAhead) await api.RenewAsync(cancellationToken);
        return api.Current ?? throw new HttpRequestException("You're signed out. Sign in again.");
    }

    private async Task<List<T>> ListAllAsync<T>(string path, CancellationToken cancellationToken)
    {
        List<T> all = [];
        HashSet<string> seen = [];
        string? cursor = null;
        do
        {
            Page<T> page = await SendAsync<Page<T>>(HttpMethod.Get, cursor is null ? $"{path}?limit=100" : $"{path}?limit=100&cursor={Uri.EscapeDataString(cursor)}", null, null, cancellationToken);
            all.AddRange(page.Items ?? []);
            cursor = page.NextCursor;
            if (cursor is not null && !seen.Add(cursor)) throw new JsonException("The knowledge service returned the same page twice.");
        } while (cursor is not null);
        return all;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, int? version, CancellationToken cancellationToken)
    {
        MobileApiSessionData session = await SessionAsync(cancellationToken);
        if (method != HttpMethod.Get) _kept = null; // A change: the next list reads it again.
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        if (version is { } value) request.Headers.TryAddWithoutValidation("If-Match", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var response = await omni.SafeSendAsync(request, cancellationToken);
        if (!ReferenceEquals(session, api.Current) && api.Current?.Account != session.Account) throw new OperationCanceledException("The workspace changed.");
        if (!response.IsSuccessStatusCode) throw await FailureAsync(response, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.Accepted || response.Content.Headers.ContentLength == 0) return default!;
        return await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken) ?? throw new JsonException("The knowledge service sent nothing back.");
    }

    // The service's refusal: { errorCode, message }, or FastAPI's { detail: ... } around it.
    private static async Task<KnowledgeServiceException> FailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null, message = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("detail", out JsonElement detail))
            {
                if (detail.ValueKind == JsonValueKind.String) message = detail.GetString();
                else root = detail;
            }
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("errorCode", out JsonElement value) && value.ValueKind == JsonValueKind.String) code = value.GetString();
                else if (root.TryGetProperty("error_code", out value) && value.ValueKind == JsonValueKind.String) code = value.GetString();
                if (root.TryGetProperty("message", out value) && value.ValueKind == JsonValueKind.String) message = value.GetString();
            }
        }
        catch (JsonException) { }
        return new KnowledgeServiceException(response.StatusCode, code, message ?? $"The knowledge service refused ({(int)response.StatusCode}).");
    }

    // The service's refusals, in words for the owner; anything else is left to the screen (a connection that dropped).
    private static async Task<T> WriteAsync<T>(string? label, Func<Task<T>> write)
    {
        try { return await write(); }
        catch (KnowledgeServiceException refused) when (RefusalFor(refused, label) is { } words) { throw words; }
    }

    private static KnowledgeSaveRefusedException? RefusalFor(KnowledgeServiceException refused, string? label) => refused.Code switch
    {
        "VERSION_MISMATCH" => new($"Someone else changed {label ?? "this section"} while you were editing.", sectionChanged: true),
        "FORBIDDEN" or "USER_NOT_VALID" => new("You don't have permission to change your business knowledge. Ask the workspace owner."),
        "RATE_LIMITED" => new("That's a lot of changes in a minute. Wait a moment, then try again."),
        "VALIDATION" => new(refused.Message),
        "SECTION_NOT_FOUND" => new("That section can't be changed here. Pull to refresh and try again."),
        "REVIEW_ITEM_NOT_FOUND" => new("This is no longer waiting. Pull to refresh to see the latest."),
        "ALREADY_DECIDED" => new("This was already decided. Pull to refresh to see the latest."),
        "RETRIEVAL_UNAVAILABLE" => new("Reading links isn't available right now. Try again later."),
        "INVALID_FILE" => new("That file can't be read. Files need to be under 10 MB."),
        _ when refused.Status == HttpStatusCode.ServiceUnavailable => new("Your business knowledge can't be changed right now. Try again in a minute."),
        _ => null,
    };

    private static IReadOnlyList<string> Statements(string text) =>
        [.. Regex.Split(text.Trim(), @"(?<=[.!?])\s+|\n+").Select(statement => statement.Trim()).Where(statement => statement.Length > 1).Distinct()];

    private static string KeyOf(string label) => Sections.FirstOrDefault(section => section.Value.Label == label).Key ?? "other";

    private static string? SectionFor(KnowledgeTopic topic) => topic switch
    {
        KnowledgeTopic.Products => "products", KnowledgeTopic.Prices => "prices_offers", KnowledgeTopic.Delivery => "delivery",
        KnowledgeTopic.Payment => "payment", KnowledgeTopic.Hours => "hours_contact", KnowledgeTopic.Returns => "returns",
        KnowledgeTopic.Handover => "handover", _ => null,
    };

    private KnowledgeFact FactFromCard(string cardId, DecisionResult? result)
    {
        string? sectionKey = _cardMeta.TryGetValue(cardId, out var meta) ? meta.Section : null;
        (string label, KnowledgeTopic topic) = SectionOf(sectionKey);
        return new KnowledgeFact(result?.ItemIds?.FirstOrDefault() ?? cardId, topic, "", FactState.Known, null, DateTimeOffset.UtcNow, label);
    }

    private sealed record Page<T>(List<T>? Items, string? NextCursor);
    // The service's bodies are strict: a field it doesn't know is refused, so an empty one is left out.
    private sealed record NewItem(string Text, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Section = null);
    private sealed record SectionText(string Text);
    private sealed record Added(List<Item> Items, List<string>? Replaced);
    private sealed record Section(string Key, int Version, int ItemCount, List<Item> Items);
    private sealed record Source(string? Origin, string? Label);
    private sealed record Item(string Id, string? Section, string Text, List<Source>? Sources, DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt, string? Kind = null);
    private sealed record Option(string Text, Source? Source);
    private sealed record Card(string Id, string Type, string? Section, string? Text, string? Question, List<Source>? Sources,
        List<Option>? Options, int AskedCount, List<string>? Channels, DateTimeOffset? LastAskedAt, DateTimeOffset? CreatedAt);
    private sealed record Decision(string Action, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null);
    private sealed record DecisionResult(string Id, string State, string? DecisionId, List<string>? ItemIds);
    private sealed record LinkRequest(List<string> Links);
    // The main API answers in its own names (fileId…); the AI service takes them in its (file_id…).
    private sealed record StoredFile(string FileId, string FileName, string ContentType, long SizeBytes);
    private sealed record IntroFile(string FileId, string FileName, string ContentType, long SizeBytes);
    private sealed record IntroRequest(List<IntroFile> Files);
}

/// <summary>The knowledge service refused a request: its status, its code (VERSION_MISMATCH…) and its message.</summary>
public sealed class KnowledgeServiceException(HttpStatusCode status, string? code, string message) : HttpRequestException(message, null, status)
{
    public HttpStatusCode Status { get; } = status;
    public string? Code { get; } = code;
}
