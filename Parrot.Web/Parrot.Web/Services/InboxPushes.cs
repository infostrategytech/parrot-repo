using Parrot.Application.Messaging;

namespace Parrot.Web.Services;

/// <summary>What a pushed message is, for the Inbox's counts and sounds.</summary>
public static class InboxPushes
{
    /// <summary>A customer's own message: not the business's reply, and not an event line ("A task was created from this
    /// conversation", "A team member took over"), which arrives as a system message. Only these count as unread, play the
    /// new-message sound and reopen the reply window (designer, 11 December 2026, as the phone; the server counts the same).</summary>
    public static bool FromCustomer(StoredMessage message) =>
        !message.Outgoing && !string.Equals(message.Type, "system", StringComparison.OrdinalIgnoreCase);
}
