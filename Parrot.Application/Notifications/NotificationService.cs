using Microsoft.Extensions.Logging;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Application.Notifications;

/// <summary>
/// Sends notifications: keeps one per person for the bell, tells their open pages the bell changed, and pushes it to
/// their phones when it's a type that reaches a phone (<see cref="NotificationPush.Rules"/>). The bell is what counts:
/// a page or push that doesn't arrive is caught up on the next read, so only keeping it can fail the call.
/// </summary>
public sealed class NotificationService(
    INotificationRepository notifications,
    IAuthSessionRepository sessions,
    IPushSender push,
    INotificationLive live,
    TimeProvider clock,
    ILogger<NotificationService> logger)
{
    public const int DefaultTake = 50;
    public const int MaxTake = 200;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    /// <summary>Tells each recipient (once each, however often named). The people it was new for.</summary>
    public async Task<IReadOnlyList<string>> NotifyAsync(Notice notice, IEnumerable<string> recipients, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(notice.WorkspaceId);
        DateTime now = Now;
        string text = string.IsNullOrWhiteSpace(notice.Text) ? NotificationPush.Headline(notice.Type) : notice.Text.Trim();
        List<string> told = [];
        List<string> people = [.. recipients.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)];
        int recipientsCount = people.Count;
        foreach (string userId in people)
        {
            UserNotification kept = new()
            {
                WorkspaceId = notice.WorkspaceId,
                UserId = userId,
                Type = notice.Type.ToString(),
                Group = notice.Group.ToString(),
                Kind = notice.Kind.ToString(),
                Mark = notice.Mark.ToString(),
                Text = text,
                Detail = Clean(notice.Detail),
                Place = notice.Place,
                Href = notice.Href,
                SubjectId = notice.SubjectId,
                DedupeKey = notice.DedupeKey,
                AgentId = notice.AgentId,
                AgentName = notice.AgentName,
                CreatedAt = now,
            };
            if (await notifications.AddAsync(kept, ct)) told.Add(userId);
        }

        logger.LogInformation("notifications.kept Type={Type} Workspace={WorkspaceId} New={New} Repeats={Repeats}",
            notice.Type, notice.WorkspaceId, told.Count, recipientsCount - told.Count);
        if (told.Count == 0) return told;
        await TellPagesAsync(notice.WorkspaceId, told, ct);
        foreach (string userId in told) await PushAsync(notice, userId, ct);
        return told;
    }

    public async Task<IReadOnlyList<NotificationItem>> ListAsync(string userId, string workspaceId, int? take, CancellationToken ct = default)
    {
        int n = Math.Clamp(take ?? DefaultTake, 1, MaxTake);
        IReadOnlyList<UserNotification> found = await notifications.ListAsync(userId, workspaceId, n, ct);
        return found.Select(NotificationItems.From).ToList();
    }

    public async Task<UnreadNotifications> UnreadAsync(string userId, string workspaceId, CancellationToken ct = default) =>
        new(await notifications.CountUnreadAsync(userId, workspaceId, null, ct));

    /// <summary>Marks one read, or with null all of them. False when that one isn't theirs (or is gone).</summary>
    public async Task<bool> MarkReadAsync(string userId, string workspaceId, Guid? id, CancellationToken ct = default)
    {
        int changed = await notifications.MarkReadAsync(userId, workspaceId, id, Now, ct);
        if (changed > 0) await TellPagesAsync(workspaceId, [userId], ct);
        // Marking one already read is fine; only one that isn't there is not.
        return changed > 0 || id is not { } one || await notifications.ExistsAsync(userId, workspaceId, one, ct);
    }

    /// <summary>
    /// What an action was about has been done, wherever it was done (the question answered, the task finished): its
    /// open actions are marked done for everyone who had them.
    /// </summary>
    public async Task ResolveAsync(string workspaceId, NotificationType type, string subjectId, NotificationResolution resolution,
        string? note = null, CancellationToken ct = default)
    {
        IReadOnlyList<string> people = await notifications.ResolveAsync(workspaceId, type.ToString(), subjectId, resolution.ToString(), Clean(note), Now, ct);
        if (people.Count > 0) await TellPagesAsync(workspaceId, people, ct);
    }

    private async Task TellPagesAsync(string workspaceId, IReadOnlyCollection<string> userIds, CancellationToken ct)
    {
        try
        {
            await live.ChangedAsync(workspaceId, userIds, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "notifications.live_failed Workspace={WorkspaceId}; pages catch up on their next read", workspaceId);
        }
    }

    private async Task PushAsync(Notice notice, string userId, CancellationToken ct)
    {
        // Stored per-person choices aren't kept yet: everyone has the defaults (Important for every group).
        if (NotificationPush.Rule(notice.Type) is not { } rule || !NotificationPush.Allows(notice.Type, NotificationSettings.Defaults))
        {
            Skipped(notice, userId, "bell_only");
            return;
        }

        if (!push.Configured)
        {
            Skipped(notice, userId, "no_firebase_key");
            return;
        }

        try
        {
            IReadOnlyList<string> tokens = await sessions.ListPushTokensAsync(userId, notice.WorkspaceId, Now, ct);
            if (tokens.Count == 0)
            {
                Skipped(notice, userId, "no_phones");
                return;
            }

            int waiting = Math.Max(1, await notifications.CountUnreadAsync(userId, notice.WorkspaceId, notice.Type.ToString(), ct));
            PushPayload payload = new(rule.Channel, NotificationPush.GroupKey(notice.Type), NotificationPush.Headline(notice.Type, waiting),
                notice.Href, waiting, Clean(notice.Detail));
            IReadOnlyList<string> dead = await push.SendAsync(tokens, payload, ct);
            foreach (string token in dead) await sessions.ForgetPushTokenAsync(token, Now, ct);
            logger.LogInformation("notifications.pushed Type={Type} Workspace={WorkspaceId} UserId={UserId} Phones={Phones} Gone={Gone}",
                notice.Type, notice.WorkspaceId, userId, tokens.Count, dead.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "notifications.push_failed Type={Type} Workspace={WorkspaceId} UserId={UserId}; it's in the bell",
                notice.Type, notice.WorkspaceId, userId);
        }
    }

    /// <summary>
    /// Pushes a test notification to this person's own phones, now, and says what happened: whether the server has a
    /// Firebase key, how many phones they have signed in, and what Firebase said. Only the push: nothing is kept for
    /// the bell, so trying it leaves nothing behind.
    /// </summary>
    public async Task<PushTestResult> TestPushAsync(string userId, string workspaceId, CancellationToken ct = default)
    {
        if (!push.Configured) return Tested(PushTestResult.Skipped("no_firebase_key", "The server has no Firebase key, so it can't push."));
        IReadOnlyList<string> tokens = await sessions.ListPushTokensAsync(userId, workspaceId, Now, ct);
        if (tokens.Count == 0)
            return Tested(PushTestResult.Skipped("no_phones", "No phone has registered for push on this account. Sign in again in the app."));

        try
        {
            PushPayload payload = new(PushChannel.NeedsYou, TestGroupKey, TestHeadline, TestHref, 1, "If you can see this, push to this phone works.");
            IReadOnlyList<string> dead = await push.SendAsync(tokens, payload, ct);
            foreach (string token in dead) await sessions.ForgetPushTokenAsync(token, Now, ct);
            return Tested(dead.Count == tokens.Count
                ? new PushTestResult("failed", "phones_gone", tokens.Count, dead.Count,
                    "Firebase no longer knows this account's phones; they've been forgotten. Sign in again in the app.")
                : new PushTestResult("sent", null, tokens.Count, dead.Count, "Firebase accepted it. It should be on the phone now."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "notifications.test_failed UserId={UserId}", userId);
            return Tested(new PushTestResult("failed", "firebase_error", tokens.Count, 0, $"Firebase refused it ({ex.GetType().Name}). The API log has the details."));
        }

        PushTestResult Tested(PushTestResult result)
        {
            logger.LogInformation("notifications.test Status={Status} Reason={Reason} Workspace={WorkspaceId} UserId={UserId} Phones={Phones} Gone={Gone}",
                result.Status, result.Reason, workspaceId, userId, result.Phones, result.Gone);
            return result;
        }
    }

    public const string TestHeadline = "Test notification from yára.";
    public const string TestGroupKey = "test";
    public const string TestHref = "/dashboard";

    private void Skipped(Notice notice, string userId, string reason) =>
        logger.LogInformation("notifications.push_skipped Reason={Reason} Type={Type} Workspace={WorkspaceId} UserId={UserId}",
            reason, notice.Type, notice.WorkspaceId, userId);

    /// <summary>The detail and notes are one line on a lock screen: trimmed, and kept short.</summary>
    private static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= UserNotificationLimits.Detail ? line : line[..(UserNotificationLimits.Detail - 1)] + "…";
    }
}

/// <summary>What a test push did. Status: sent, skipped or failed; Reason says why when it wasn't sent.</summary>
public sealed record PushTestResult(string Status, string? Reason, int Phones, int Gone, string Message)
{
    public static PushTestResult Skipped(string reason, string message) => new("skipped", reason, 0, 0, message);
}

/// <summary>The longest each text of a notification is kept.</summary>
public static class UserNotificationLimits
{
    public const int Type = 64, Text = 300, Detail = 300, Place = 64, Href = 512, SubjectId = 128, DedupeKey = 200, AgentId = 128, AgentName = 200;
}
