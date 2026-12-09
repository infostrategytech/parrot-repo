using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Inbox search across every conversation and its messages (designer, 7 December 2026: "let's connect the search"), the
/// API's api/conversations/search, done by the backend on 6 December. Only conversations the person can reach come back.
/// </summary>
public sealed partial class ApiInboxData : IInboxSearch
{
    bool IInboxSearch.Available => true;

    public async Task<InboxSearchPage> SearchAsync(string workspace, string query, string? cursor, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        var path = $"api/conversations/search?q={Uri.EscapeDataString(query.Trim())}&limit=20" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");
        var page = await api.RequestAsync<SearchPageDto>(HttpMethod.Get, path, null, cancellationToken);
        RequireWorkspace(workspace);
        return new([.. (page.Results ?? []).Select(hit => new InboxSearchHit(new(hit.ConnectionId, hit.Sender), hit.Name, hit.Channel,
            [.. (hit.Snippets ?? []).Select(snippet => new InboxSearchSnippet(snippet.Text, snippet.Outgoing, Utc(snippet.SentAt), snippet.MessageId))]))], page.NextCursor);
    }

    private sealed record SearchPageDto(List<SearchHitDto>? Results, string? NextCursor);
    private sealed record SearchHitDto(Guid ConnectionId, string Sender, string Name, string? Channel, List<SearchSnippetDto>? Snippets);
    private sealed record SearchSnippetDto(string Text, bool Outgoing, DateTime SentAt, string? MessageId = null);
}
