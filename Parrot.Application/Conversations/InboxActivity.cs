using Parrot.Application.Audit;
using Parrot.Application.Customers;

namespace Parrot.Application.Conversations;

/// <summary>
/// What the team does in a conversation, for the activity log: taking over from the AI and handing back, internal
/// notes, pins, and answering or closing an agent's question. Each is logged as the person signed in, in the
/// conversation's workspace, about its customer: their name when the customer list knows them, else what the
/// channel calls them (a number, a handle). Never throws.
/// </summary>
public sealed class InboxActivity(IAuditTrail audit, ICustomerRepository customers)
{
    private const int NoteShown = 120;

    public async Task TakenOverAsync(string workspaceId, Guid connectionId, string sender, int? minutes, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.InboxTakenOver,
            minutes is { } m ? $"{m} minute{(m == 1 ? "" : "s")}" : null, ct);

    public async Task AiResumedAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.InboxAiResumed, null, ct);

    public async Task NoteAddedAsync(string workspaceId, Guid connectionId, string sender, string text, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.InboxNoteAdded, Shorten(text), ct);

    public async Task NoteDeletedAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.InboxNoteDeleted, null, ct);

    public async Task PinnedAsync(string workspaceId, Guid connectionId, string sender, bool pinned, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, pinned ? AuditActions.InboxPinned : AuditActions.InboxUnpinned, null, ct);

    /// <summary>The person answered an agent's question; saved for next time teaches every agent the answer.</summary>
    public async Task QuestionAnsweredAsync(string workspaceId, Guid connectionId, string sender, string? answer, bool savedForNextTime, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.AgentQuestionAnswered,
            savedForNextTime ? $"{Shorten(answer)} (saved for next time)" : Shorten(answer), ct);

    public async Task QuestionDismissedAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct = default) =>
        await RecordAsync(workspaceId, connectionId, sender, AuditActions.AgentQuestionDismissed, null, ct);

    private async Task RecordAsync(string workspaceId, Guid connectionId, string sender, string action, string? detail, CancellationToken ct) =>
        await audit.RecordWorkspaceChangeAsync(workspaceId, action, await CustomerAsync(workspaceId, connectionId, sender, ct), detail, ct: ct);

    private async Task<string> CustomerAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct)
    {
        try
        {
            if (await customers.FindByIdentityAsync(workspaceId, connectionId, sender, ct) is { } found
                && !string.IsNullOrWhiteSpace(found.Primary.Name))
            {
                return found.Primary.Name;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The name is a nicety: the sender still says who it was.
        }

        return sender;
    }

    private static string? Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= NoteShown ? flat : flat[..(NoteShown - 1)] + "…";
    }
}
