using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Saved replies, the workspace's own (designer, 7 December 2026: the API's api/saved-replies, as the web's Inbox uses
/// them): listed for anyone who can read conversations; added, changed and deleted by anyone who can reply. Kept for a
/// couple of minutes per person and workspace, so the sheet opens at once, and updated by every change made here.
/// </summary>
public sealed partial class ApiInboxData : IInboxSavedReplies
{
    // Its own: the class's Available is the task lines' (not connected), not this.
    bool IInboxSavedReplies.Available => true;
    bool IInboxSavedReplies.CanManage => HasPermission("conversations.reply");

    private static readonly TimeSpan SavedFresh = TimeSpan.FromMinutes(2);
    private (string Account, DateTimeOffset At, IReadOnlyList<InboxSavedReply> Replies)? _savedReplies;

    public async Task<IReadOnlyList<InboxSavedReply>> ListAsync(string workspace, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        var account = api.Current?.Account ?? throw new InvalidOperationException("Sign in to continue.");
        if (_savedReplies is { } kept && kept.Account == account && DateTimeOffset.UtcNow - kept.At < SavedFresh) return kept.Replies;
        var rows = await api.RequestAsync<List<SavedReplyDto>>(HttpMethod.Get, "api/saved-replies", null, cancellationToken);
        IReadOnlyList<InboxSavedReply> replies = [.. rows.Where(row => !string.IsNullOrWhiteSpace(row.Body)).Select(Saved)];
        if (api.Current?.Account == account) _savedReplies = (account, DateTimeOffset.UtcNow, replies);
        return replies;
    }

    public async Task<InboxSavedReply> CreateAsync(string workspace, string title, string text, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        var saved = Saved(await api.RequestAsync<SavedReplyDto>(HttpMethod.Post, "api/saved-replies", new { title, body = text }, cancellationToken));
        KeepSaved(list => [saved, .. list]);
        return saved;
    }

    public async Task<InboxSavedReply> UpdateAsync(string workspace, string id, string title, string text, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        var saved = Saved(await api.RequestAsync<SavedReplyDto>(HttpMethod.Put, $"api/saved-replies/{Uri.EscapeDataString(id)}", new { title, body = text }, cancellationToken));
        KeepSaved(list => [.. list.Select(reply => reply.Id == id ? saved : reply)]);
        return saved;
    }

    public async Task DeleteAsync(string workspace, string id, CancellationToken cancellationToken)
    {
        RequireWorkspace(workspace);
        await api.SendOkAsync(HttpMethod.Delete, $"api/saved-replies/{Uri.EscapeDataString(id)}", null, cancellationToken);
        KeepSaved(list => [.. list.Where(reply => reply.Id != id)]);
    }

    private void KeepSaved(Func<IReadOnlyList<InboxSavedReply>, IReadOnlyList<InboxSavedReply>> change)
    {
        if (_savedReplies is { } kept && kept.Account == api.Current?.Account) _savedReplies = (kept.Account, kept.At, change(kept.Replies));
    }

    private static InboxSavedReply Saved(SavedReplyDto row) =>
        new(row.Id, string.IsNullOrWhiteSpace(row.Title) ? row.Body : row.Title, row.Body);

    private sealed record SavedReplyDto(string Id, string? Title, string Body);
}
