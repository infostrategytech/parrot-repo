using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The AI service's orientation for one agent, as the signed-in owner (the web's OrientationApi, on the phone's
/// session): a typed turn whose answer streams back, the forms it sends, and its progress. Only against the production
/// backend, as the agents themselves (<see cref="ApiMobileAgentDirectory"/>): a test sign-in never goes to it.
/// </summary>
public sealed class ApiMobileOrientation(MobileApiSession api, HttpClient streams, HttpClient calls) : IMobileOrientation
{
    // A test sign-in never reaches the AI service: only the production addresses here.
    public ApiMobileOrientation(MobileApiSession api) : this(api, Streams, Calls) { }

    private static readonly Uri Address = new("https://api.omni.irechargetech.com/");
    // Replies and streams are read as they arrive, so no timeout: each read is cancelled by the screen reading it.
    private static readonly HttpClient Streams = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = Address,
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private static readonly HttpClient Calls = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = Address,
        Timeout = TimeSpan.FromSeconds(20),
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public bool Available => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl);

    // With nothing said yet, the agent speaks first (trigger_user), as on the web.
    public IAsyncEnumerable<string> StartAsync(string agentId, CancellationToken cancellationToken) =>
        TextAsync(agentId, new MultipartFormDataContent { { new StringContent("true"), "trigger_user" } }, cancellationToken);

    public IAsyncEnumerable<string> SendAsync(string agentId, string text, CancellationToken cancellationToken) =>
        TextAsync(agentId, new MultipartFormDataContent { { new StringContent(text), "text" } }, cancellationToken);

    public async IAsyncEnumerable<MobileOrientationForm> FormsAsync(string agentId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((string? id, string data) in EventsAsync($"api/v1/orientation/forms/stream/{Uri.EscapeDataString(agentId)}",
                           $"orientation.form.{agentId}", cancellationToken))
        {
            if (!string.IsNullOrWhiteSpace(id) && ParseForm(id, data) is { } form) yield return form;
        }
    }

    public async IAsyncEnumerable<MobileOrientationProgress> ProgressStreamAsync(string agentId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((_, string data) in EventsAsync($"api/v1/orientation/progress/stream/{Uri.EscapeDataString(agentId)}",
                           $"orientation.progress.{agentId}", cancellationToken))
        {
            if (ParseProgress(data) is { } progress) yield return progress;
        }
    }

    // Without a last id, only a message from the last 30 seconds comes again; the same one can come twice (MessageId).
    public async IAsyncEnumerable<Parrot.Web.Services.OrientationMessage> MessagesAsync(string agentId, string? lastEventId,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((string? id, string data) in EventsAsync($"api/v1/orientation/messages/stream/{Uri.EscapeDataString(agentId)}",
                           $"orientation.message.{agentId}", cancellationToken, lastEventId))
        {
            if (Parrot.Web.Services.OrientationMessage.Read(id, data) is { } message) yield return message;
        }
    }

    public async Task<MobileOrientationProgress> ProgressAsync(string agentId, CancellationToken cancellationToken)
    {
        MobileApiSessionData session = Session();
        using HttpRequestMessage request = Request(HttpMethod.Get, $"api/v1/orientation/progress/{Uri.EscapeDataString(agentId)}/detail", session);
        using HttpResponseMessage response = await calls.SafeSendAsync(request, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<MobileOrientationProgress>(Json, cancellationToken)
            ?? throw new JsonException("The AI service returned an empty response.");
    }

    // Submitting a form approves that topic's review; the service stops sending it.
    public async Task AnswerAsync(string agentId, MobileOrientationForm form, IReadOnlyDictionary<string, object?> answers, CancellationToken cancellationToken)
    {
        MobileApiSessionData session = Session();
        using HttpRequestMessage request = Request(HttpMethod.Post, $"api/v1/orientation/forms/answer/{Uri.EscapeDataString(agentId)}", session);
        request.Content = JsonContent.Create(new FormAnswer(form.EventId, form.ReviewId, JsonSerializer.Serialize(answers)), options: Json);
        using HttpResponseMessage response = await calls.SafeSendAsync(request, cancellationToken);
        await EnsureAsync(response, cancellationToken);
    }

    // The voice session comes back in camelCase (signedUrl), unlike the other routes.
    private static readonly JsonSerializerOptions VoiceJson = new(JsonSerializerDefaults.Web);

    public async Task<Parrot.SharedComponents.Services.AiVoiceSession> StartVoiceAsync(string agentId, CancellationToken cancellationToken)
    {
        MobileApiSessionData session = Session();
        using HttpRequestMessage request = Request(HttpMethod.Post, $"api/v1/orientation/voice/session/{Uri.EscapeDataString(agentId)}", session);
        using HttpResponseMessage response = await calls.SafeSendAsync(request, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<Parrot.SharedComponents.Services.AiVoiceSession>(VoiceJson, cancellationToken) is { SignedUrl.Length: > 0 } voice
            ? voice : throw new JsonException("The AI service didn't start the voice chat.");
    }

    private async IAsyncEnumerable<string> TextAsync(string agentId, MultipartFormDataContent body, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        MobileApiSessionData session = Session();
        using MultipartFormDataContent content = body;
        using HttpRequestMessage request = Request(HttpMethod.Post, $"api/v1/orientation/text/{Uri.EscapeDataString(agentId)}", session);
        request.Content = content;
        using HttpResponseMessage response = await streams.SafeSendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using StreamReader reader = new(stream, Encoding.UTF8);
        char[] buffer = new char[512];
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            if (!ReferenceEquals(session, api.Current)) yield break;
            yield return new string(buffer, 0, count);
        }
    }

    // The events with this name in a server-sent event stream; comments (": keep-alive") and others are left out.
    private async IAsyncEnumerable<(string? Id, string Data)> EventsAsync(string path, string name, [EnumeratorCancellation] CancellationToken cancellationToken,
        string? lastEventId = null)
    {
        MobileApiSessionData session = Session();
        using HttpRequestMessage request = Request(HttpMethod.Get, path, session);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrEmpty(lastEventId)) request.Headers.Add("Last-Event-ID", lastEventId);
        using HttpResponseMessage response = await streams.SafeSendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        await EnsureAsync(response, cancellationToken);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using StreamReader reader = new(stream, Encoding.UTF8);
        string? id = null, eventName = null;
        List<string> data = [];
        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            if (!ReferenceEquals(session, api.Current)) yield break;
            if (line.Length == 0)
            {
                if (data.Count > 0 && eventName == name) yield return (id, string.Join("\n", data));
                id = eventName = null;
                data.Clear();
                continue;
            }
            if (line.StartsWith(':')) continue;
            int colon = line.IndexOf(':');
            string field = colon < 0 ? line : line[..colon];
            string value = colon < 0 ? "" : line[(colon + 1)..];
            if (value.StartsWith(' ')) value = value[1..];
            switch (field)
            {
                case "id": id = value; break;
                case "event": eventName = value; break;
                case "data": data.Add(value); break;
            }
        }
    }

    private MobileApiSessionData Session() => Available && api.Current is { Token.Length: > 0 } session ? session
        : throw new MobileAgentSaveException("Sign in to talk to your agent.");

    private static HttpRequestMessage Request(HttpMethod method, string path, MobileApiSessionData session)
    {
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        return request;
    }

    // The service's own words where it gave them ("message"), else a plain failure with its status.
    private static async Task EnsureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        string? message = null;
        try { message = (await response.Content.ReadFromJsonAsync<ServiceError>(Json, cancellationToken))?.Message; }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { }
        throw new MobileAgentSaveException(message is { Length: > 0 } words ? words : "We couldn't reach your agent. Check your connection and try again.", response.StatusCode);
    }

    private static MobileOrientationProgress? ParseProgress(string json)
    {
        try { return JsonSerializer.Deserialize<MobileOrientationProgress>(json, Json); }
        catch (JsonException) { return null; }
    }

    // The data is { review_id, form }, the form being its own JSON as a string. One that doesn't read is skipped.
    private static MobileOrientationForm? ParseForm(string eventId, string json)
    {
        try
        {
            FormData? data = JsonSerializer.Deserialize<FormData>(json);
            if (data is null || string.IsNullOrWhiteSpace(data.ReviewId) || string.IsNullOrWhiteSpace(data.Form)) return null;
            using JsonDocument form = JsonDocument.Parse(data.Form);
            return new MobileOrientationForm(eventId, data.ReviewId, form.RootElement.Clone());
        }
        catch (JsonException) { return null; }
    }

    private sealed record FormData([property: JsonPropertyName("review_id")] string ReviewId, [property: JsonPropertyName("form")] string Form);
    private sealed record FormAnswer(string EventId, string ReviewId, string Answer);
    private sealed record ServiceError(string? Message);
}
