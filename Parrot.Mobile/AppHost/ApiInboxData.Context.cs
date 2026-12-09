using System.Net;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

public sealed partial class ApiInboxData : IInboxNotes, IInboxCustomerData
{
    public bool CanAddNote => HasPermission("conversations.reply");
    public bool CanDeleteNote => HasPermission("conversations.reply");

    async Task<IReadOnlyList<InboxNote>> IInboxNotes.ListAsync(string workspace, InboxConversationKey key, CancellationToken token)
    {
        RequireWorkspace(workspace);
        var notes = await RequestContextAsync<List<NoteDto>>(HttpMethod.Get, Path(key, "notes"), null, token);
        RequireWorkspace(workspace);
        return notes.Select(Note).ToList();
    }

    public async Task<InboxNote> AddAsync(string workspace, InboxConversationKey key, string text, string? about, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (!CanAddNote) throw new InvalidOperationException("Your role can’t add internal notes.");
        text = text.Trim();
        if (text.Length is 0 or > InboxNote.MaxLength)
            throw new InvalidOperationException("Write a note of up to 2,000 characters.");
        var result = await RequestContextAsync<NoteDto>(HttpMethod.Post, Path(key, "notes"), new { Text = text }, token);
        RequireWorkspace(workspace);
        return Note(result);
    }

    public async Task DeleteAsync(string workspace, InboxConversationKey key, string noteId, CancellationToken token)
    {
        RequireWorkspace(workspace);
        if (!CanDeleteNote || string.IsNullOrWhiteSpace(noteId))
            throw new InvalidOperationException("This note can't be deleted.");
        await api.SendOkAsync(HttpMethod.Delete, Path(key, $"notes/{Uri.EscapeDataString(noteId)}"), null, token);
        RequireWorkspace(workspace);
    }

    async Task<InboxCustomerDetails> IInboxCustomerData.ReadAsync(string workspace, InboxConversationKey key, CancellationToken token)
    {
        RequireWorkspace(workspace);
        var row = await RowAsync(workspace, key, token);
        RequireWorkspace(workspace);
        var platformLink = InboxPlatformLink.For(row?.Channel, key.Sender);
        // Who they are and their tasks, side by side rather than one after the other (designer, 7 December 2026).
        var tasksAvailable = taskBoard?.Available == true;
        var tasksRead = tasksAvailable && taskBoard is not null ? taskBoard.RecentAsync(workspace, token) : null;
        CustomerDto? customer = null;
        try
        {
            var lookup = await RequestContextAsync<CustomerLookupDto>(HttpMethod.Get,
                $"api/customers/resolve?connectionId={key.ConnectionId}&sender={Uri.EscapeDataString(key.Sender)}", null, token);
            customer = lookup.Profile?.Customer;
        }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Forbidden)
        {
            // Inbox access doesn't imply permission to see the separate Customers directory.
        }
        RequireWorkspace(workspace);
        var linked = (customer?.Identities ?? []).Where(identity => identity.ConnectionId != Guid.Empty && !string.IsNullOrWhiteSpace(identity.Sender))
            .Select(identity => new InboxCustomerProfile(new(identity.ConnectionId, identity.Sender), identity.Platform,
                string.IsNullOrWhiteSpace(identity.Username) ? identity.Sender : identity.Username))
            .DistinctBy(profile => profile.Conversation).ToList();
        IReadOnlyList<InboxCustomerTask> tasks = [];
        string? tasksError = null;
        if (tasksRead is not null)
        {
            try
            {
                // An exact connection and sender match, never the customer's name or a guessed cross-channel link.
                tasks = (await tasksRead)
                    .Where(item => item.Customer?.Conversation == key && item.Task.Kind != "Question" && item.Task.Status is not ("Done" or "Cancelled"))
                    .Select(item => item.Task).ToArray();
            }
            catch (HttpRequestException)
            { tasksError = "Linked tasks couldn’t load."; }
        }
        RequireWorkspace(workspace);
        return new InboxCustomerDetails(customer?.Email, customer?.Phone, null, tasks, linked, platformLink, taskBoard?.CanCreate == true)
        { TasksAvailable = tasksAvailable, TasksError = tasksError };
    }

    public async Task<InboxCustomerMediaPage> MediaAsync(string workspace, InboxConversationKey key, string? before, CancellationToken token)
    {
        RequireWorkspace(workspace);
        var path = Path(key, "media") + (before is null ? "" : $"&before={Uri.EscapeDataString(before)}");
        var page = await RequestContextAsync<MediaPageDto>(HttpMethod.Get, path, null, token);
        RequireWorkspace(workspace);
        var items = page.Items.Select((item, index) =>
        {
            // A separate namespace keeps gallery entries from replacing an attached file in the thread.
            var file = File(workspace, key, $"gallery:{before}:{item.MessageId}", index, item.Media);
            return new InboxCustomerMedia(new(item.MessageId, "", false, "read", Utc(item.ReceivedAt), Attachments: [file]), file);
        }).ToList();
        return new InboxCustomerMediaPage(items, page.NextBefore);
    }

    private async Task<T> RequestContextAsync<T>(HttpMethod method, string path, object? body, CancellationToken token)
    {
        try { return await api.RequestAsync<T>(method, path, body, token); }
        catch (Exception error) when (error is System.Text.Json.JsonException or UnauthorizedAccessException)
        { throw new HttpRequestException("The service couldn't load this conversation detail.", error); }
    }

    private static InboxNote Note(NoteDto note) => new(note.Id, note.Text, note.AuthorName, Utc(note.CreatedAt));
    private sealed record NoteDto(string Id, string Text, string AuthorName, DateTime CreatedAt);
    private sealed record CustomerLookupDto(CustomerProfileDto? Profile);
    private sealed record CustomerProfileDto(CustomerDto Customer);
    private sealed record CustomerDto(string? Email, string? Phone, List<CustomerIdentityDto>? Identities);
    private sealed record CustomerIdentityDto(Guid ConnectionId, string Platform, string Sender, string? Username);
    private sealed record MediaPageDto(List<MediaItemDto> Items, string? NextBefore);
    private sealed record MediaItemDto(string MessageId, DateTime ReceivedAt, MediaDto Media);
}
