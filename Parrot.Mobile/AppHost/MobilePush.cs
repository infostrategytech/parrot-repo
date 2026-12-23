using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.AppHost;

/// <summary>Whether this phone lets yára notify: not asked yet, allowed, or turned off (in Android's settings, or by
/// refusing twice, after which only the phone's settings can turn it back on).</summary>
public enum MobilePushPermission { Unknown, NotAsked, Allowed, Blocked, Unsupported }

/// <summary>One notification on the phone: the type's fixed headline, then the detail that says whether to open it now
/// (the customer, the task, the amount: the bell's second line), the channel it rings on, and the page it opens.
/// Repeats share a GroupKey, so the phone shows one with a count and the newest's detail. Where the phone is set to
/// hide sensitive content on the lock screen, only the headline shows there.</summary>
public sealed record MobilePushMessage(PushChannel Channel, string GroupKey, string Title, string Route, int Count = 1, string? Detail = null)
{
    /// <summary>Set when the push can be answered from the notification itself: one agent question, in one chat.</summary>
    public MobilePushAnswerTarget? Answer { get; init; }
    /// <summary>Set when the push can be decided from the notification itself: one agent request, in one chat.</summary>
    public MobilePushApprovalTarget? Approval { get; init; }
    /// <summary>Set for a customer's messages in a chat you've taken over: shown as the chat, with Reply and Mark as read.</summary>
    public MobilePushChatTarget? Chat { get; init; }
}

/// <summary>The chat a notification can act on: the workspace, the chat, and who is on the other side.</summary>
public abstract record MobilePushTarget(string Workspace, Guid ConnectionId, string Sender, string Name);

/// <summary>Your agent, waiting on you in a chat: its question, or an action it needs your approval for.</summary>
public abstract record MobilePushAgentTarget(string Workspace, Guid ConnectionId, string Sender, string AgentName)
    : MobilePushTarget(Workspace, ConnectionId, Sender, AgentName)
{
    /// <summary>The agent's own character and colour ("pip", "violet"), as the chat shows them, so the notification
    /// wears the agent's face rather than a letter (designer, 21 December 2026).</summary>
    public string? AvatarStyle { get; init; }
    public string? AvatarTone { get; init; }
    /// <summary>What the agent says: its question, or the action it asks to take.</summary>
    public abstract string Says { get; }
}

/// <summary>
/// Which agent question a notification answers (designer, 21 December 2026: answer your agent without opening yára):
/// the workspace and the chat it was asked in, the agent, and its words. The answer goes through the same action as
/// the chat's own Answer, so the agent and the chat see it exactly as if it were typed there.
/// </summary>
public sealed record MobilePushAnswerTarget(string Workspace, Guid ConnectionId, string Sender, string AgentName, string Question)
    : MobilePushAgentTarget(Workspace, ConnectionId, Sender, AgentName)
{
    public override string Says => Question;
}

/// <summary>
/// An action your agent needs your approval for: the chat it's in, and the action in the agent's words. It's never
/// decided on the notification (designer, 21 December 2026: a mistaken tap can cost the business). Review opens the
/// chat with the request open, where Approve and Don’t allow are, with the conversation behind it.
/// </summary>
public sealed record MobilePushApprovalTarget(string Workspace, Guid ConnectionId, string Sender, string AgentName, string Action)
    : MobilePushAgentTarget(Workspace, ConnectionId, Sender, AgentName)
{
    /// <summary>The request's id, when the push names it; otherwise its words identify it.</summary>
    public string? ApprovalId { get; init; }
    public override string Says => Action;
}

/// <summary>
/// A customer writing in a chat you've taken over, so your agent isn't replying (designer, 21 December 2026: only those
/// reach the phone; chats your agents handle never do). Their newest messages, oldest first, as messaging apps show them.
/// </summary>
public sealed record MobilePushChatTarget(string Workspace, Guid ConnectionId, string Sender, string CustomerName, IReadOnlyList<string> Messages)
    : MobilePushTarget(Workspace, ConnectionId, Sender, CustomerName)
{
    /// <summary>Where the customer wrote ("whatsapp", "instagram"…), said after their name ("Chioma Eze · WhatsApp"),
    /// never alone as the title, where "WhatsApp" read as a message from WhatsApp itself (designer, 21 December 2026).</summary>
    public string? Channel { get; init; }

    /// <summary>The agent the chat goes back to ("Return to Kora"), or null when several share it ("Return to your
    /// agents"), as the chat's own button says.</summary>
    public string? AgentName { get; init; }
    public string ReturnLabel => AgentName is { } agent ? $"Return to {agent}" : "Return to your agents";

    /// <summary>The Inbox avatar's seed, so the customer has the same colour here as in the list.</summary>
    public string AvatarSeed => $"{ConnectionId}:{Sender}";

    public string? ChannelName => Channel switch
    {
        "whatsapp" => "WhatsApp", "instagram" => "Instagram", "facebook" => "Messenger", "tiktok" => "TikTok", _ => null,
    };
}

/// <summary>Sample data only: a customer's message arriving, as the API's push for it would.</summary>
public sealed record MobileChatArrival(string Workspace, Guid ConnectionId, string Sender, string CustomerName, string Text, string? Channel = null);

/// <summary>An answer or reply typed into a notification, or its Mark as read, on its way to the app.</summary>
public sealed record MobilePushReply(string GroupKey, string Route, MobilePushTarget Target, string Text)
{
    public bool MarkRead { get; init; }
    /// <summary>Return to Kora, from the notification of a chat you took over.</summary>
    public bool ReturnToAgent { get; init; }
}

/// <summary>Things handed to the app from outside its page; held until it listens, so nothing typed is lost.</summary>
public sealed class MobilePushQueue<T>
{
    private readonly List<T> _waiting = [];
    private Action<T>? _listener;

    public void Post(T item)
    {
        Action<T>? listener;
        lock (_waiting)
        {
            listener = _listener;
            if (listener is null) { _waiting.Add(item); return; }
        }
        listener(item);
    }

    public void Listen(Action<T> listener)
    {
        T[] queued;
        lock (_waiting) { _listener = listener; queued = [.. _waiting]; _waiting.Clear(); }
        foreach (var item in queued) listener(item);
    }

    public void Stop(Action<T> listener)
    {
        lock (_waiting) if (_listener == listener) _listener = null;
    }
}

/// <summary>Sample data only: customers' messages arriving, for the phone to show as the API's chat push would.</summary>
public static class MobileChatArrivals
{
    public static MobilePushQueue<MobileChatArrival> Queue { get; } = new();
}

/// <summary>
/// Answers typed into notifications. The phone hands them here from outside the app's page; the app sends them as soon
/// as it's listening (at once when it's running, as it is whenever a sample notification was posted), so a reply typed
/// on the lock screen is never lost.
/// </summary>
public static class MobilePushAnswers
{
    private static readonly MobilePushQueue<MobilePushReply> Queue = new();

    public static void Post(MobilePushReply reply) => Queue.Post(reply);
    /// <summary>The app listens; anything typed before it was ready is handed over now.</summary>
    public static void Listen(Action<MobilePushReply> listener) => Queue.Listen(listener);
    public static void Stop(Action<MobilePushReply> listener) => Queue.Stop(listener);
}

/// <summary>
/// The phone's own notifications (designer, 25 November 2026). Asking is the person's choice, at a moment that explains
/// why: after naming the business, or from Settings, never on first launch. Remote push (Firebase on Android, Apple's
/// service on iPhone) arrives through the same messages once the API sends them; until then Settings › Notifications
/// can send sample ones to try the lock screen, channels and tap-to-open.
/// </summary>
public interface IMobilePush
{
    bool Available { get; }
    Task<MobilePushPermission> PermissionAsync();
    /// <summary>Shows the phone's own permission prompt where it still can; otherwise returns the state as it is.</summary>
    Task<MobilePushPermission> RequestAsync();
    /// <summary>yára's page in the phone's settings, where notifications and each channel can be changed.</summary>
    void OpenSettings();
    Task ShowAsync(MobilePushMessage message);
    /// <summary>Takes one off the phone, when it was handled somewhere else.</summary>
    Task ClearAsync(string groupKey);

    /// <summary>After an answer typed into a notification: sent (a short "Sent to Kora" that goes by itself) or not
    /// ("Your answer wasn't sent", which opens the chat to try there).</summary>
    Task ShowAnswerResultAsync(MobilePushReply reply, bool sent) => Task.CompletedTask;

    /// <summary>The person's own switch for push on this phone (Settings › Notifications), on top of Android's
    /// permission: off, nothing is posted here (the API stops sending to this phone once it keeps the choice).</summary>
    bool Enabled { get; }
    void SetEnabled(bool on);
}

/// <summary>Whether this phone has been offered notifications (the page with the reasons) since it was installed, so
/// the Overview offers them once to someone who signed in rather than signed up, and never again after "Not now".</summary>
public static class MobileNotificationOffer
{
    private const string OfferedKey = "yara.notifications.offered";
    public static bool Offered => Preferences.Default.Get(OfferedKey, false);
    public static void MarkOffered() => Preferences.Default.Set(OfferedKey, true);
}

public sealed class UnavailableMobilePush : IMobilePush
{
    public bool Available => false;
    public Task<MobilePushPermission> PermissionAsync() => Task.FromResult(MobilePushPermission.Unsupported);
    public Task<MobilePushPermission> RequestAsync() => Task.FromResult(MobilePushPermission.Unsupported);
    public void OpenSettings() { }
    public Task ShowAsync(MobilePushMessage message) => Task.CompletedTask;
    public Task ClearAsync(string groupKey) => Task.CompletedTask;
    public bool Enabled => false;
    public void SetEnabled(bool on) { }
}

/// <summary>The browser preview: the prompt is pretended (allowed once asked), and nothing reaches a tray.</summary>
public sealed class PreviewMobilePush : IMobilePush
{
    private MobilePushPermission _state = MobilePushPermission.NotAsked;
    public bool Available => true;
    public IReadOnlyList<MobilePushMessage> Shown => _shown;
    private readonly List<MobilePushMessage> _shown = [];
    public Task<MobilePushPermission> PermissionAsync() => Task.FromResult(_state);
    public Task<MobilePushPermission> RequestAsync() { if (_state == MobilePushPermission.NotAsked) _state = MobilePushPermission.Allowed; return Task.FromResult(_state); }
    public void OpenSettings() { }
    public Task ShowAsync(MobilePushMessage message) { _shown.RemoveAll(item => item.GroupKey == message.GroupKey); _shown.Add(message); return Task.CompletedTask; }
    public Task ClearAsync(string groupKey) { _shown.RemoveAll(item => item.GroupKey == groupKey); return Task.CompletedTask; }
    public bool Enabled { get; private set; } = true;
    public void SetEnabled(bool on) => Enabled = on;
}
