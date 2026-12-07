using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Features.Auth.State;

namespace Parrot.Web.Services;

// Reads into the web app's own InboxContracts, a superset of the API's
// conversation records: the API's fields plus the optional ones the inbox
// design uses. Today's API leaves those out, so they read as null.
public sealed class ConversationClient(HttpClient http, AuthState auth, IConfiguration? configuration = null)
{
    // Where the browser reaches the API. The web server may call it by an internal name (parrot-api:8080 in
    // Docker) that the browser can't resolve, so file addresses use the public one when it's set.
    private Uri? BrowserApi => Uri.TryCreate(configuration?["ApiSettings:PublicBaseUrl"], UriKind.Absolute, out Uri? publicApi)
        ? publicApi
        : http.BaseAddress;

    public Task<List<InboxConversationDto>> ListAsync(int skip, CancellationToken ct) =>
        RequestAsync<List<InboxConversationDto>>(HttpMethod.Get, $"api/conversations?skip={skip}&take=50", null, ct);
    public async Task<InboxMessagePageDto> ReadAsync(Guid connection, string sender, string? before, CancellationToken ct)
    {
        var page = await RequestAsync<InboxMessagePageDto>(HttpMethod.Get, Path(connection, sender) + (before is null ? "" : $"&before={Uri.EscapeDataString(before)}"), null, ct);
        return page with { Messages = [.. page.Messages.Select(m => m.Attachments is { Count: > 0 } files ? m with { Attachments = [.. files.Select(Resolve)] } : m)] };
    }
    /// <summary>Every file the customer sent, newest first. Pass the last page's NextBefore for the next one.</summary>
    public async Task<InboxMediaPageDto> MediaAsync(Guid connection, string sender, string? before, CancellationToken ct)
    {
        var page = await RequestAsync<InboxMediaPageDto>(HttpMethod.Get,
            $"api/conversations/{connection}/media?sender={Uri.EscapeDataString(sender)}" + (before is null ? "" : $"&before={Uri.EscapeDataString(before)}"), null, ct);
        return page with { Items = [.. page.Items.Select(i => i with { Media = Resolve(i.Media) })] };
    }
    // The API sends a file's address relative to itself; the browser needs the whole address, since the inbox is another site.
    private InboxMediaDto Resolve(InboxMediaDto media) =>
        media.Url is { } url && !media.IsLink && BrowserApi is { } api && !Uri.IsWellFormedUriString(url, UriKind.Absolute)
            ? media with { Url = new Uri(api, url).ToString() }
            : media;
    public Task<InboxMessageDto> SendAsync(Guid connection, string sender, InboxReplyDto request, CancellationToken ct) =>
        RequestAsync<InboxMessageDto>(HttpMethod.Post, Path(connection, sender), request, ct);
    /// <summary>Sends a picture or document, with the typed text as its caption. The same request id makes a retry safe.</summary>
    public async Task<InboxMessageDto> SendFileAsync(Guid connection, string sender, Guid requestId, string? caption, InboxPendingFile file, CancellationToken ct,
        string? replyToMessageId = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(requestId.ToString()), "RequestId" } };
        if (!string.IsNullOrWhiteSpace(caption)) form.Add(new StringContent(caption), "Caption");
        if (replyToMessageId is not null) form.Add(new StringContent(replyToMessageId), "ReplyToMessageId");
        form.Add(new ByteArrayContent(file.Bytes), "File", file.Name);
        using var response = await SendAsync(HttpMethod.Post,
            $"api/conversations/{connection}/attachments?sender={Uri.EscapeDataString(sender)}", form, ct);
        var message = await response.Content.ReadFromJsonAsync<InboxMessageDto>(cancellationToken: ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
        return message.Attachments is { Count: > 0 } files ? message with { Attachments = [.. files.Select(Resolve)] } : message;
    }
    /// <summary>Sends a voice note. The same request id makes a retry safe.</summary>
    public async Task<InboxMessageDto> SendVoiceAsync(Guid connection, string sender, Guid requestId,
        Parrot.SharedComponents.Features.Inbox.InboxPendingAttachment voice, CancellationToken ct)
    {
        MultipartFormDataContent form = new() { { new StringContent(requestId.ToString()), "RequestId" } };
        ByteArrayContent fileContent = new(voice.Content.ToArray());
        fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(voice.ContentType);
        form.Add(fileContent, "File", voice.Name);
        using HttpResponseMessage response = await SendAsync(HttpMethod.Post,
            $"api/conversations/{connection}/voice?sender={Uri.EscapeDataString(sender)}", form, ct);
        return await response.Content.ReadFromJsonAsync<InboxMessageDto>(cancellationToken: ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    /// <summary>Full-text search across conversations and messages. Query must be at least 2 characters.</summary>
    public Task<InboxSearchPageDto> SearchAsync(string q, string? cursor, int limit, CancellationToken ct) =>
        RequestAsync<InboxSearchPageDto>(HttpMethod.Get,
            $"api/conversations/search?q={Uri.EscapeDataString(q)}&limit={limit}{(cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")}", null, ct);

    /// <summary>Lists all workspace saved replies, optionally filtered by keyword.</summary>
    public Task<IReadOnlyList<InboxSavedReply>> ListSavedRepliesAsync(CancellationToken ct) =>
        RequestAsync<IReadOnlyList<InboxSavedReply>>(HttpMethod.Get, "api/saved-replies", null, ct);

    /// <summary>Creates a workspace saved reply.</summary>
    public Task<InboxSavedReply> CreateSavedReplyAsync(string title, string body, CancellationToken ct) =>
        RequestAsync<InboxSavedReply>(HttpMethod.Post, "api/saved-replies",
            new { Title = title, Body = body }, ct);

    /// <summary>Updates a workspace saved reply.</summary>
    public Task<InboxSavedReply> UpdateSavedReplyAsync(string id, string title, string body, CancellationToken ct) =>
        RequestAsync<InboxSavedReply>(HttpMethod.Put, $"api/saved-replies/{Uri.EscapeDataString(id)}",
            new { Title = title, Body = body }, ct);

    /// <summary>Deletes a workspace saved reply.</summary>
    public async Task DeleteSavedReplyAsync(string id, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, $"api/saved-replies/{Uri.EscapeDataString(id)}", null, ct);

    public Task<InboxUnreadDto> UnreadAsync(CancellationToken ct) =>
        RequestAsync<InboxUnreadDto>(HttpMethod.Get, "api/conversations/unread", null, ct);
    public Task<InboxMarkReadResultDto> MarkReadAsync(Guid connection, string sender, string upToMessageId, CancellationToken ct) =>
        RequestAsync<InboxMarkReadResultDto>(HttpMethod.Post,
            $"api/conversations/{connection}/read?sender={Uri.EscapeDataString(sender)}", new InboxMarkReadDto(upToMessageId), ct);
    public async Task SetPinnedAsync(Guid connection, string sender, bool pinned, CancellationToken ct) =>
        await RequestAsync<InboxPinDto>(HttpMethod.Put, $"api/conversations/{connection}/pin?sender={Uri.EscapeDataString(sender)}", new InboxPinDto(pinned), ct);
    /// <summary>Returns the inbox total, which counts a conversation marked unread.</summary>
    public Task<InboxUnreadDto> SetMarkedUnreadAsync(Guid connection, string sender, bool markedUnread, CancellationToken ct) =>
        RequestAsync<InboxUnreadDto>(HttpMethod.Put,
            $"api/conversations/{connection}/marked-unread?sender={Uri.EscapeDataString(sender)}", new InboxMarkedUnreadDto(markedUnread), ct);
    public Task<List<InboxNoteDto>> NotesAsync(Guid connection, string sender, CancellationToken ct) =>
        RequestAsync<List<InboxNoteDto>>(HttpMethod.Get, NotesPath(connection, sender), null, ct);
    public Task<InboxNoteDto> AddNoteAsync(Guid connection, string sender, string text, CancellationToken ct) =>
        RequestAsync<InboxNoteDto>(HttpMethod.Post, NotesPath(connection, sender), new InboxAddNoteDto(text), ct);
    public async Task DeleteNoteAsync(Guid connection, string sender, string noteId, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, $"api/conversations/{connection}/notes/{Uri.EscapeDataString(noteId)}?sender={Uri.EscapeDataString(sender)}", null, ct);
    /// <summary>Human takes over from the AI. Minutes null means until they hand back manually.</summary>
    public async Task TakeOverAsync(Guid connection, string sender, int? minutes, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post, $"api/conversations/{connection}/human-takeover?sender={Uri.EscapeDataString(sender)}",
            new { Minutes = minutes }, ct);
    /// <summary>Hands the conversation back to the AI. Safe to call even when no takeover is active.</summary>
    public async Task ReturnToAiAsync(Guid connection, string sender, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, $"api/conversations/{connection}/human-takeover?sender={Uri.EscapeDataString(sender)}", null, ct);
    /// <summary>Approves or denies an AI agent's pending approval request. Decision is "approved" or "denied".</summary>
    public Task<Parrot.Application.Agents.ApprovalDecisionResponse> DecideApprovalAsync(
        string approvalId, string decision, string? instruction, CancellationToken ct) =>
        RequestAsync<Parrot.Application.Agents.ApprovalDecisionResponse>(
            HttpMethod.Post, $"api/ai-operations/approvals/{Uri.EscapeDataString(approvalId)}",
            new Parrot.Application.Agents.ApprovalDecisionRequest(decision, instruction), ct);
    /// <summary>Closes an agent's question in this conversation without a reply. Not found when it is no longer open.</summary>
    public async Task MarkQuestionDoneAsync(Guid connection, string sender, string questionId, CancellationToken ct) =>
        await SendAsync(HttpMethod.Post,
            $"api/conversations/{connection}/questions/{Uri.EscapeDataString(questionId)}/done?sender={Uri.EscapeDataString(sender)}", null, ct);
    /// <summary>
    /// Gives the agent that asked the person's answer, which closes the question; the result says whether the agent replies
    /// to the customer. Not found when it is no longer open.
    /// </summary>
    public Task<Parrot.Application.Contracts.Conversations.QuestionAnswerResponse> AnswerQuestionAsync(
        Guid connection, string sender, string questionId, string answer, bool saveForNextTime, CancellationToken ct) =>
        RequestAsync<Parrot.Application.Contracts.Conversations.QuestionAnswerResponse>(HttpMethod.Post,
            $"api/conversations/{connection}/questions/{Uri.EscapeDataString(questionId)}/answer?sender={Uri.EscapeDataString(sender)}",
            new Parrot.Application.Contracts.Conversations.QuestionAnswerRequest(answer, saveForNextTime), ct);
    private static string NotesPath(Guid connection, string sender) => $"api/conversations/{connection}/notes?sender={Uri.EscapeDataString(sender)}";
    private static string Path(Guid connection, string sender) => $"api/conversations/{connection}/messages?sender={Uri.EscapeDataString(sender)}";
    private static readonly JsonSerializerOptions WriteOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    private async Task<T> RequestAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var response = await SendAsync(method, path, body, ct);
        return await response.Content.ReadFromJsonAsync<T>(cancellationToken: ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    // The response, once it is known to have succeeded; a failure becomes an HttpRequestException carrying the API's message.
    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct) =>
        SendAsync(method, path, body is null ? null : JsonContent.Create(body, options: WriteOptions), ct);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        var token = auth.IsAuthenticated ? auth.CurrentUser!.Token : throw new InvalidOperationException("Sign in to load messages.");
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        // Null optional fields are left out, so the API sees the body it expects.
        request.Content = content;
        var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            var text = "Could not complete the request. Check your connection and try again.";
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (json.RootElement.TryGetProperty("message", out var message)) text = message.GetString() ?? text;
            }
            catch (JsonException) { }
            throw new HttpRequestException(text, null, response.StatusCode);
        }
    }
}
