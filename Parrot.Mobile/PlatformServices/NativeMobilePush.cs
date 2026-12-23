using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Storage;
using Parrot.Mobile.AppHost;
using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// Android: yára's notifications in the phone's own tray and lock screen, on one channel per group (so each can have
/// its own sound, or be silenced, in Android's settings), opening the page they're about when tapped. The permission is
/// asked only when the person chooses to, and once Android stops showing its prompt, Settings sends them to the
/// phone's own page for yára instead. Pushes from the API (YaraMessagingService) are shown the same way. iPhone comes
/// with the Mac: until then it says it isn't available.
/// </summary>
public sealed class NativeMobilePush : IMobilePush
{
    public const string RouteExtra = "yara.route", DismissExtra = "yara.dismiss";
    private const string AskedKey = "yara.notifications.asked", EnabledKey = "yara.notifications.on";

    public bool Available => OperatingSystem.IsAndroid();

    // Kept on this phone, and on to start: turning push on in Android is the person's yes. Sounds are Android's own, per channel.
    public bool Enabled => Preferences.Default.Get(EnabledKey, true);
    public void SetEnabled(bool on)
    {
        Preferences.Default.Set(EnabledKey, on);
        // The API starts or stops sending to this phone.
        MobilePushDevice.Nudge();
    }

    public Task<MobilePushPermission> PermissionAsync() => MainThread.InvokeOnMainThreadAsync(State);

    public Task<MobilePushPermission> RequestAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
#if ANDROID
        if (State() != MobilePushPermission.NotAsked) return State();
        Preferences.Default.Set(AskedKey, true);
        try { await Permissions.RequestAsync<Permissions.PostNotifications>(); }
        catch (Exception error) when (error is PermissionException or InvalidOperationException) { }
        MobilePushDevice.Nudge();
        return State();
#else
        await Task.CompletedTask;
        return MobilePushPermission.Unsupported;
#endif
    });

    public void OpenSettings() => MainThread.BeginInvokeOnMainThread(() =>
    {
#if ANDROID
        var context = Platform.AppContext;
        var intent = OperatingSystem.IsAndroidVersionAtLeast(26)
            ? new Android.Content.Intent(Android.Provider.Settings.ActionAppNotificationSettings).PutExtra(Android.Provider.Settings.ExtraAppPackage, context.PackageName)
            : new Android.Content.Intent(Android.Provider.Settings.ActionApplicationDetailsSettings, Android.Net.Uri.Parse("package:" + context.PackageName));
        intent.AddFlags(Android.Content.ActivityFlags.NewTask);
        try { context.StartActivity(intent); }
        catch (Android.Content.ActivityNotFoundException) { AppInfo.Current.ShowSettingsUI(); }
#endif
    });

    public Task ShowAsync(MobilePushMessage message) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        if (!Enabled || State() != MobilePushPermission.Allowed) return;
        var context = Platform.AppContext;
        EnsureChannels(context);
        var channel = NotificationPush.Channel(message.Channel);
        // A headline, as notifications have them: no full stop (the bell keeps the catalogue's sentence).
        var title = message.Title.TrimEnd('.');
        var open = new Android.Content.Intent(context, typeof(MainActivity));
        open.SetAction("yara.notification." + message.GroupKey);
        open.PutExtra(RouteExtra, message.Route);
        // Opened from a button (Open chat, Review) as well as the notification itself: off the tray either way.
        open.PutExtra(DismissExtra, message.GroupKey);
        open.AddFlags(Android.Content.ActivityFlags.SingleTop | Android.Content.ActivityFlags.ClearTop);
        var pending = Android.App.PendingIntent.GetActivity(context, message.GroupKey.GetHashCode(), open,
            Android.App.PendingIntentFlags.UpdateCurrent | Android.App.PendingIntentFlags.Immutable);
        var color = Microsoft.Maui.Platform.ColorExtensions.ToPlatform(NativeThemePalette.Brand()).ToArgb();
        // What a lock screen set to hide sensitive content shows instead: the headline alone.
        var headlineOnly = new AndroidX.Core.App.NotificationCompat.Builder(context, channel.Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetContentTitle(title)!
            .SetColor(color)!
            .Build();
        var builder = new AndroidX.Core.App.NotificationCompat.Builder(context, channel.Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetContentTitle(title)!
            .SetAutoCancel(true)!
            .SetContentIntent(pending)!
            .SetColor(color)!
            .SetCategory(channel.Interrupts ? AndroidX.Core.App.NotificationCompat.CategoryReminder : AndroidX.Core.App.NotificationCompat.CategoryStatus)!
            .SetPriority(channel.Interrupts ? AndroidX.Core.App.NotificationCompat.PriorityHigh : AndroidX.Core.App.NotificationCompat.PriorityDefault)!
            // The detail shows wherever the phone shows notification content; the phone's own privacy setting decides
            // the lock screen, as for messaging apps.
            .SetVisibility(AndroidX.Core.App.NotificationCompat.VisibilityPrivate)!
            .SetPublicVersion(headlineOnly)!
            .SetNumber(message.Count)!;
        if (message.Chat is { } chat)
        {
            Chat(context, builder, message, chat);
        }
        else if (message.Answer is { } target)
        {
            Answerable(context, builder, message, target, pending);
        }
        else if (message.Approval is { } request)
        {
            Reviewable(context, builder, message, request, pending);
        }
        else if (!string.IsNullOrWhiteSpace(message.Detail))
        {
            builder.SetContentText(message.Detail);
            // Long details open to their full text when the notification is expanded.
            builder.SetStyle(new AndroidX.Core.App.NotificationCompat.BigTextStyle().BigText(message.Detail));
        }
        // Everything else joins yára's stack too, after the conversations (designer, 21 December 2026: as other apps keep
        // theirs together). Sign-ins stay on their own, so a security alert is never tucked away.
        var stacks = message.Channel != PushChannel.Security;
        if (stacks && message.Chat is null && message.Answer is null && message.Approval is null)
            InStack(builder, title, message.Detail ?? "", Math.Max(1, message.Count), StackOthers);
        var shown = builder.Build()!;
        AndroidX.Core.App.NotificationManagerCompat.From(context)!.Notify(message.GroupKey, 1, shown);
        if (stacks) UpdateStack(context, message.GroupKey, shown);
#endif
    });

    public Task ShowAnswerResultAsync(MobilePushReply reply, bool sent) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        AnswerResult(Platform.AppContext, reply, sent);
#endif
    });

    public Task ClearAsync(string groupKey) => MainThread.InvokeOnMainThreadAsync(() =>
    {
#if ANDROID
        AndroidX.Core.App.NotificationManagerCompat.From(Platform.AppContext)!.Cancel(groupKey, 1);
        UpdateStack(Platform.AppContext, groupKey, null);
#endif
    });

#if ANDROID
    public const string AnswerKey = "yara.answer";
    private const string ActionPrefix = "yara.notification.act";
    private const string KindAnswer = "answer", KindReply = "reply", KindRead = "read", KindReturn = "return";

    // An agent's question, answered where it lands (designer, 21 December 2026: chosen over quick-answer chips, which
    // sent in one tap, and the plain notification): the agent's message in a chat, as messaging apps show one, with
    // Answer and Open chat. Answer opens a field on the notification itself; on a locked phone Android asks to unlock
    // first, as for any reply.
    private static void Answerable(Android.Content.Context context, AndroidX.Core.App.NotificationCompat.Builder builder, MobilePushMessage message,
        MobilePushAnswerTarget target, Android.App.PendingIntent? open)
    {
        builder.SetStyle(Conversation(context, target, null));
        builder.SetCategory(AndroidX.Core.App.NotificationCompat.CategoryMessage);
        AsConversation(context, builder, target, message.Route);
        InStack(builder, AgentLabel(target), target.Question, 1, StackQuestions);
        var input = new AndroidX.Core.App.RemoteInput.Builder(AnswerKey).SetLabel($"Answer {target.AgentName}")!;
        builder.AddAction(TypedAction(context, "Answer", input, message, target, KindAnswer));
        builder.SetAllowSystemGeneratedContextualActions(false);
        builder.AddAction(new AndroidX.Core.App.NotificationCompat.Action.Builder(Resource.Drawable.yara_notification, "Open chat", open).Build());
    }

    // An action your agent needs your approval for, shown as its question is: the agent's request as a message in a chat.
    // Never decided here (designer, 21 December 2026: a mistaken tap can cost the business, and the notification can't
    // show the conversation behind it). Review, like tapping it, opens the chat with the request open to decide, as the
    // Overview's Review does; a locked phone asks to unlock first.
    private static void Reviewable(Android.Content.Context context, AndroidX.Core.App.NotificationCompat.Builder builder, MobilePushMessage message,
        MobilePushApprovalTarget request, Android.App.PendingIntent? open)
    {
        builder.SetStyle(Conversation(context, request, null));
        builder.SetCategory(AndroidX.Core.App.NotificationCompat.CategoryMessage);
        AsConversation(context, builder, request, message.Route);
        InStack(builder, AgentLabel(request), request.Action, 1, StackQuestions);
        builder.AddAction(new AndroidX.Core.App.NotificationCompat.Action.Builder(Resource.Drawable.yara_notification, "Review", open).Build());
        builder.SetAllowSystemGeneratedContextualActions(false);
    }

    // A customer writing in a chat you've taken over (designer, 21 December 2026), as WhatsApp shows a message: who
    // wrote and their words, newest last, with Reply (typed on the notification) and Mark as read. Tapping opens the chat.
    private static void Chat(Android.Content.Context context, AndroidX.Core.App.NotificationCompat.Builder builder, MobilePushMessage message, MobilePushChatTarget chat)
    {
        builder.SetStyle(ChatConversation(context, chat, null));
        builder.SetCategory(AndroidX.Core.App.NotificationCompat.CategoryMessage);
        AsConversation(context, builder, chat, message.Route);
        builder.SetContentText(chat.Messages.LastOrDefault());
        InStack(builder, ChatLabel(chat), chat.Messages.LastOrDefault() ?? "", Math.Max(1, chat.Messages.Count), StackChats);
        var input = new AndroidX.Core.App.RemoteInput.Builder(AnswerKey).SetLabel($"Reply to {FirstName(chat.CustomerName)}")!;
        builder.AddAction(TypedAction(context, "Reply", input, message, chat, KindReply));
        // Only yára can: give the chat back to your agent without opening the app (designer, 21 December 2026).
        builder.AddAction(new AndroidX.Core.App.NotificationCompat.Action.Builder(Resource.Drawable.yara_notification, chat.ReturnLabel,
                ActionIntent(context, message.GroupKey, message.Route, chat, KindReturn, typed: false))
            .SetShowsUserInterface(false)!
            .Build());
        builder.AddAction(new AndroidX.Core.App.NotificationCompat.Action.Builder(Resource.Drawable.yara_notification, "Mark as read",
                ActionIntent(context, message.GroupKey, message.Route, chat, KindRead, typed: false))
            .SetSemanticAction(AndroidX.Core.App.NotificationCompat.Action.SemanticActionMarkAsRead)!
            .SetShowsUserInterface(false)!
            .Build());
        builder.SetAllowSystemGeneratedContextualActions(false);
    }

    private static string FirstName(string name) => name.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? name;

    private static AndroidX.Core.App.NotificationCompat.Action TypedAction(Android.Content.Context context, string label,
        AndroidX.Core.App.RemoteInput.Builder input, MobilePushMessage message, MobilePushTarget target, string kind) =>
        new AndroidX.Core.App.NotificationCompat.Action.Builder(Resource.Drawable.yara_notification, label,
                ActionIntent(context, message.GroupKey, message.Route, target, kind, typed: true))
            .AddRemoteInput(input.Build())!
            .SetSemanticAction(AndroidX.Core.App.NotificationCompat.Action.SemanticActionReply)!
            .SetShowsUserInterface(false)!
            // Only the words offered here: no replies made up by Android, which can't know the business.
            .SetAllowGeneratedReplies(false)!
            .Build()!;

    // The agent's question or request as a message in a chat, with the agent's own face; once answered, the answer under
    // it as the person's own.
    private static AndroidX.Core.App.NotificationCompat.MessagingStyle Conversation(Android.Content.Context context, MobilePushAgentTarget target, string? answer)
    {
        var agent = AgentPerson(context, target);
        var style = new AndroidX.Core.App.NotificationCompat.MessagingStyle(You());
        // One to one, as a chat with a person is, so Android shows it with the conversations; its name ("Kora has a
        // question") comes from the conversation shortcut.
        style.SetGroupConversation(false);
        style.AddMessage(target.Says, Java.Lang.JavaSystem.CurrentTimeMillis(), agent);
        if (answer is not null) style.AddMessage(answer, Java.Lang.JavaSystem.CurrentTimeMillis(), (AndroidX.Core.App.Person?)null);
        return style;
    }

    // The customer's messages under their name, beside their Inbox avatar with where they wrote on it (designer,
    // 21 December 2026: "WhatsApp" as the title read as a message from WhatsApp itself); once replied, the reply under them.
    private static AndroidX.Core.App.NotificationCompat.MessagingStyle ChatConversation(Android.Content.Context context, MobilePushChatTarget chat, string? reply)
    {
        var customer = CustomerPerson(context, chat);
        var style = new AndroidX.Core.App.NotificationCompat.MessagingStyle(You());
        var now = Java.Lang.JavaSystem.CurrentTimeMillis();
        foreach (var text in chat.Messages) style.AddMessage(text, now, customer);
        if (reply is not null) style.AddMessage(reply, now, (AndroidX.Core.App.Person?)null);
        return style;
    }

    private static AndroidX.Core.App.Person You() => new AndroidX.Core.App.Person.Builder().SetName("You")!.Build()!;

    // The conversation's name, which Android shows as the title. The person carries the same name, so Android doesn't
    // say it again before the message. Where the customer wrote is said here, as Android's own yára badge sits on her
    // avatar and hides any other line at the top (designer, 21 December 2026).
    private static string AgentLabel(MobilePushAgentTarget target) =>
        target is MobilePushApprovalTarget ? $"{target.AgentName} needs your approval" : $"{target.AgentName} has a question";
    private static string ChatLabel(MobilePushChatTarget chat) => chat.ChannelName is { } where ? $"{chat.CustomerName} · {where}" : chat.CustomerName;

    private static AndroidX.Core.App.Person AgentPerson(Android.Content.Context context, MobilePushAgentTarget target) =>
        new AndroidX.Core.App.Person.Builder().SetName(AgentLabel(target))!.SetKey("agent:" + target.AgentName)!
            .SetIcon(AndroidX.Core.Graphics.Drawable.IconCompat.CreateWithBitmap(PushAvatars.Agent(context, target.AvatarStyle, target.AvatarTone)))!
            .Build()!;

    private static AndroidX.Core.App.Person CustomerPerson(Android.Content.Context context, MobilePushChatTarget chat) =>
        new AndroidX.Core.App.Person.Builder().SetName(ChatLabel(chat))!.SetKey("customer:" + chat.AvatarSeed)!
            .SetIcon(AndroidX.Core.Graphics.Drawable.IconCompat.CreateWithBitmap(PushAvatars.Customer(context, chat.CustomerName, chat.AvatarSeed)))!
            .Build()!;

    // Shown as a conversation, as WhatsApp's are (designer, 21 December 2026): the face large at the start, with yára's
    // badge on it, under the conversation's name. Android takes both from a conversation shortcut, so an agent's question
    // is named "Kora has a question". Like WhatsApp's, the newest also show on a long press of yára's icon (Android keeps
    // one hidden from there apart, and doesn't use it for the notification). Without one (an older phone, or Android
    // refusing), it's still the same notification, smaller.
    private static void AsConversation(Android.Content.Context context, AndroidX.Core.App.NotificationCompat.Builder builder, MobilePushTarget target, string route)
    {
        var (id, label, person, face) = target switch
        {
            MobilePushChatTarget chat => ($"chat:{chat.AvatarSeed}", ChatLabel(chat), CustomerPerson(context, chat),
                PushAvatars.Customer(context, chat.CustomerName, chat.AvatarSeed)),
            // A request has its own conversation: Android names each by its shortcut, and one shared would rename the other.
            MobilePushAgentTarget agent => ($"{(agent is MobilePushApprovalTarget ? "approval" : "agent")}:{agent.AgentName}", AgentLabel(agent),
                AgentPerson(context, agent), PushAvatars.Agent(context, agent.AvatarStyle, agent.AvatarTone)),
            _ => ("", "", null, null),
        };
        if (person is null || face is null) return;
        try
        {
            var open = new Android.Content.Intent(context, typeof(MainActivity)).SetAction("yara.conversation." + id)!;
            open.PutExtra(RouteExtra, route);
            open.AddFlags(Android.Content.ActivityFlags.SingleTop | Android.Content.ActivityFlags.ClearTop);
            var shortcut = new AndroidX.Core.Content.PM.ShortcutInfoCompat.Builder(context, id)
                .SetShortLabel(label)!
                .SetLongLived(true)!
                .SetPerson(person)!
                // As an adaptive picture: a plain one, Android shrinks onto a grey disc.
                .SetIcon(AndroidX.Core.Graphics.Drawable.IconCompat.CreateWithAdaptiveBitmap(PushAvatars.Adaptive(face)))!
                .SetIntent(open)!
                .Build()!;
            AndroidX.Core.Content.PM.ShortcutManagerCompat.PushDynamicShortcut(context, shortcut);
            builder.SetShortcutId(id);
        }
        // Refused: the same notification without the large face.
        catch (Exception error) when (error is Java.Lang.Exception or InvalidOperationException) { Android.Util.Log.Warn("yara.push", error.Message); }
    }

    // Answer, Reply and Mark as read go to PushAnswerReceiver without opening the app. Typed ones are mutable, as
    // Android fills in the words.
    private static Android.App.PendingIntent ActionIntent(Android.Content.Context context, string groupKey, string route, MobilePushTarget target, string kind, bool typed)
    {
        var intent = new Android.Content.Intent(context, typeof(PushAnswerReceiver)).SetAction($"{ActionPrefix}.{kind}.{groupKey}")!;
        intent.PutExtra("kind", kind).PutExtra("group", groupKey).PutExtra("route", route).PutExtra("workspace", target.Workspace)
            .PutExtra("connection", target.ConnectionId.ToString()).PutExtra("sender", target.Sender).PutExtra("name", target.Name);
        if (target is MobilePushAnswerTarget answer) intent.PutExtra("question", answer.Question).PutExtra("avatarStyle", answer.AvatarStyle).PutExtra("avatarTone", answer.AvatarTone);
        if (target is MobilePushChatTarget chat) intent.PutExtra("messages", chat.Messages.ToArray()).PutExtra("channel", chat.Channel).PutExtra("agent", chat.AgentName);
        var flags = Android.App.PendingIntentFlags.UpdateCurrent | (typed
            ? OperatingSystem.IsAndroidVersionAtLeast(31) ? Android.App.PendingIntentFlags.Mutable : 0
            : Android.App.PendingIntentFlags.Immutable);
        return Android.App.PendingIntent.GetBroadcast(context, $"{kind}{groupKey}".GetHashCode(), intent, flags)!;
    }

    /// <summary>What Android handed the receiver: the answer or reply and where it goes, or a Mark as read; null when
    /// there's nothing to do.</summary>
    public static MobilePushReply? ReadAction(Android.Content.Intent intent)
    {
        if (!Guid.TryParse(intent.GetStringExtra("connection"), out var connection)) return null;
        var kind = intent.GetStringExtra("kind") ?? KindAnswer;
        var (workspace, sender, name) = (intent.GetStringExtra("workspace") ?? "", intent.GetStringExtra("sender") ?? "", intent.GetStringExtra("name") ?? "");
        MobilePushTarget target = kind == KindAnswer
            ? new MobilePushAnswerTarget(workspace, connection, sender, name.Length > 0 ? name : "Your agent", intent.GetStringExtra("question") ?? "")
                { AvatarStyle = intent.GetStringExtra("avatarStyle"), AvatarTone = intent.GetStringExtra("avatarTone") }
            : new MobilePushChatTarget(workspace, connection, sender, name, intent.GetStringArrayExtra("messages") ?? [])
                { Channel = intent.GetStringExtra("channel"), AgentName = intent.GetStringExtra("agent") };
        var (group, route) = (intent.GetStringExtra("group") ?? "", intent.GetStringExtra("route") ?? MobileRoutes.Notifications);
        if (kind == KindRead) return new MobilePushReply(group, route, target, "") { MarkRead = true };
        if (kind == KindReturn) return new MobilePushReply(group, route, target, "") { ReturnToAgent = true };
        var text = AndroidX.Core.App.RemoteInput.GetResultsFromIntent(intent)?.GetCharSequence(AnswerKey)?.ToString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : new MobilePushReply(group, route, target, text);
    }

    // Right after Send, as messaging apps do: the words show under the message, quietly, while they go.
    public static void ShowSending(Android.Content.Context context, MobilePushReply reply)
    {
        var builder = Quiet(context, reply);
        if (reply.Target is MobilePushChatTarget chat)
            builder.SetContentTitle(ChatLabel(chat))!.SetContentText("Sending your reply…")!.SetStyle(ChatConversation(context, chat, reply.Text));
        else if (reply.Target is MobilePushAnswerTarget answer)
            builder.SetContentTitle($"{answer.AgentName} has a question")!.SetContentText("Sending your answer…")!.SetStyle(Conversation(context, answer, reply.Text));
        AsConversation(context, builder, reply.Target, reply.Route);
        // Stays in its place in the stack while it goes.
        if (reply.Target is MobilePushChatTarget waiting)
            InStack(builder, ChatLabel(waiting), waiting.Messages.LastOrDefault() ?? "", Math.Max(1, waiting.Messages.Count), StackChats);
        else if (reply.Target is MobilePushAnswerTarget asked)
            InStack(builder, AgentLabel(asked), asked.Question, 1, StackQuestions);
        var shown = builder.Build()!;
        AndroidX.Core.App.NotificationManagerCompat.From(context)!.Notify(reply.GroupKey, 1, shown);
        UpdateStack(context, reply.GroupKey, shown);
    }

    /// <summary>Mark as read: off the phone at once.</summary>
    public static void Dismiss(Android.Content.Context context, string groupKey)
    {
        AndroidX.Core.App.NotificationManagerCompat.From(context)!.Cancel(groupKey, 1);
        UpdateStack(context, groupKey, null);
    }

    // The yára stack (designer, 21 December 2026): every conversation that needs you, an agent's question or a customer
    // in a chat you took over, under one "Waiting on you" header in yára's words rather than a message count. Your
    // agents' questions and requests come first, then customers, newest first. Each opens to the full conversation with
    // Answer, Review, or Reply and Return to Kora. One on its own shows alone. Tasks, payments and channels join after them (designer, 21 December 2026); sign-ins stay apart.
    private const string StackGroup = "yara.conversations", StackTag = "yara.conversations.stack";
    private const string StackName = "yara.stack.name", StackText = "yara.stack.text", StackCount = "yara.stack.count";
    private const string StackHeader = "Waiting on you";
    // Android orders a stack by these: your agents' questions and requests, then customers' messages, then the rest.
    private const string StackQuestions = "1", StackChats = "2", StackOthers = "3";

    private static void InStack(AndroidX.Core.App.NotificationCompat.Builder builder, string name, string text, int count, string order)
    {
        builder.SetGroup(StackGroup);
        builder.SetSortKey(order);
        // Each conversation rings as it arrives; the stack itself never does.
        builder.SetGroupAlertBehavior(AndroidX.Core.App.NotificationCompat.GroupAlertChildren);
        var extras = new Android.OS.Bundle();
        extras.PutString(StackName, name);
        extras.PutString(StackText, text);
        extras.PutInt(StackCount, count);
        builder.AddExtras(extras);
    }

    // The stack's header, from what's in it now: the one just shown (or just removed) as given, as Android may not list
    // it yet.
    private static void UpdateStack(Android.Content.Context context, string changedTag, Android.App.Notification? shown)
    {
        if (context.GetSystemService(Android.Content.Context.NotificationService) is not Android.App.NotificationManager manager) return;
        var entries = new List<(string Name, string Text, int Count, long When, string Order)>();
        var others = new List<Android.Service.Notification.StatusBarNotification>();
        var stacked = false;
        foreach (var active in manager.GetActiveNotifications() ?? [])
        {
            if (active.Notification is not { } posted) continue;
            if (active.Tag == StackTag) { stacked = true; continue; }
            if (active.Tag == changedTag || Entry(posted) is not { } entry) continue;
            entries.Add(entry);
            others.Add(active);
        }
        if (shown is not null && Entry(shown) is { } now) entries.Add(now);

        var compat = AndroidX.Core.App.NotificationManagerCompat.From(context)!;
        if (entries.Count == 0) { compat.Cancel(StackTag, 1); return; }
        if (entries.Count == 1)
        {
            // One left: on its own, as Android shows a single one anyway (it drops the header of a stack of one). Out
            // of the stack first, as removing the stack's header takes what's still in it along.
            if (stacked)
            {
                foreach (var alone in others) Regroup(context, compat, alone, null);
                compat.Cancel(StackTag, 1);
            }
            return;
        }
        // Two or more: any shown on its own joins the stack, quietly.
        foreach (var alone in others.Where(active => active.Notification!.Group != StackGroup)) Regroup(context, compat, alone, StackGroup);
        var messages = entries.Sum(entry => entry.Count);
        var header = StackHeader;
        var ordered = entries.OrderBy(entry => entry.Order).ThenByDescending(entry => entry.When).ToArray();
        var style = new AndroidX.Core.App.NotificationCompat.InboxStyle().SetSummaryText(header)!;
        foreach (var entry in ordered)
        {
            var line = new Android.Text.SpannableString($"{entry.Name}  {entry.Text}");
            line.SetSpan(new Android.Text.Style.StyleSpan(Android.Graphics.TypefaceStyle.Bold), 0, entry.Name.Length, Android.Text.SpanTypes.ExclusiveExclusive);
            style.AddLine(line);
        }
        var open = new Android.Content.Intent(context, typeof(MainActivity)).SetAction("yara.notification." + StackTag)!;
        open.PutExtra(RouteExtra, MobileRoutes.Inbox);
        open.AddFlags(Android.Content.ActivityFlags.SingleTop | Android.Content.ActivityFlags.ClearTop);
        var summary = new AndroidX.Core.App.NotificationCompat.Builder(context, NotificationPush.Channel(PushChannel.NeedsYou).Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetColor(Microsoft.Maui.Platform.ColorExtensions.ToPlatform(NativeThemePalette.Brand()).ToArgb())!
            .SetContentTitle(header)!
            .SetContentText(string.Join(", ", ordered.Select(entry => entry.Name)))!
            .SetSubText(header)!
            .SetStyle(style)!
            .SetNumber(messages)!
            .SetCategory(AndroidX.Core.App.NotificationCompat.CategoryMessage)!
            .SetVisibility(AndroidX.Core.App.NotificationCompat.VisibilityPrivate)!
            .SetGroup(StackGroup)!
            .SetGroupSummary(true)!
            .SetGroupAlertBehavior(AndroidX.Core.App.NotificationCompat.GroupAlertChildren)!
            .SetAutoCancel(true)!
            .SetContentIntent(Android.App.PendingIntent.GetActivity(context, StackTag.GetHashCode(), open,
                Android.App.PendingIntentFlags.UpdateCurrent | Android.App.PendingIntentFlags.Immutable))!
            .Build()!;
        compat.Notify(StackTag, 1, summary);
    }

    private static void Regroup(Android.Content.Context context, AndroidX.Core.App.NotificationManagerCompat compat,
        Android.Service.Notification.StatusBarNotification active, string? group)
    {
        var again = Android.App.Notification.Builder.RecoverBuilder(context, active.Notification)!
            .SetGroup(group)!
            .SetOnlyAlertOnce(true)!
            .Build()!;
        compat.Notify(active.Tag, active.Id, again);
    }

    private static (string Name, string Text, int Count, long When, string Order)? Entry(Android.App.Notification posted) =>
        posted.Extras?.GetString(StackName) is { } name
            ? (name, posted.Extras.GetString(StackText) ?? "", Math.Max(1, posted.Extras.GetInt(StackCount, 1)), posted.When, posted.SortKey ?? StackChats)
            : null;

    // Sent: a short "Sent to Kora" that goes by itself. Not sent: it stays, and opens the chat to try there.
    private static void AnswerResult(Android.Content.Context context, MobilePushReply reply, bool sent)
    {
        if (reply.ReturnToAgent && reply.Target is MobilePushChatTarget returned)
        {
            // Returned: a short line that goes by itself. Not returned: it stays, and opens the chat to do it there.
            var agent = returned.AgentName ?? "your agents";
            var back = Quiet(context, reply)
                .SetContentTitle(sent ? $"Returned to {agent}" : $"Not returned to {agent}")!
                .SetContentText(sent
                    ? $"{(returned.AgentName ?? "Your agents")} {(returned.AgentName is null ? "are" : "is")} handling {FirstName(returned.CustomerName)}’s chat again."
                    : "Tap to return it in the chat.")!;
            if (sent) back.SetTimeoutAfter(4000);
            AndroidX.Core.App.NotificationManagerCompat.From(context)!.Notify(reply.GroupKey, 1, back.Build());
            UpdateStack(context, reply.GroupKey, null);
            return;
        }
        var chat = reply.Target is MobilePushChatTarget;
        var builder = Quiet(context, reply)
            .SetContentTitle(sent ? $"Sent to {(chat ? FirstName(reply.Target.Name) : reply.Target.Name)}" : chat ? "Your reply wasn't sent" : "Your answer wasn't sent")!
            .SetContentText(sent ? reply.Text : chat ? "Tap to reply in the chat." : "Tap to answer in the chat.")!;
        if (sent) builder.SetTimeoutAfter(4000);
        // Out of the stack: it's done (or waits for the chat), not a conversation waiting here.
        AndroidX.Core.App.NotificationManagerCompat.From(context)!.Notify(reply.GroupKey, 1, builder.Build());
        UpdateStack(context, reply.GroupKey, null);
    }

    private static AndroidX.Core.App.NotificationCompat.Builder Quiet(Android.Content.Context context, MobilePushReply reply)
    {
        EnsureChannels(context);
        var open = new Android.Content.Intent(context, typeof(MainActivity));
        open.SetAction("yara.notification." + reply.GroupKey);
        open.PutExtra(RouteExtra, reply.Route);
        open.AddFlags(Android.Content.ActivityFlags.SingleTop | Android.Content.ActivityFlags.ClearTop);
        var pending = Android.App.PendingIntent.GetActivity(context, reply.GroupKey.GetHashCode(), open,
            Android.App.PendingIntentFlags.UpdateCurrent | Android.App.PendingIntentFlags.Immutable);
        var channel = NotificationPush.Channel(PushChannel.NeedsYou);
        return new AndroidX.Core.App.NotificationCompat.Builder(context, channel.Id)
            .SetSmallIcon(Resource.Drawable.yara_notification)!
            .SetColor(Microsoft.Maui.Platform.ColorExtensions.ToPlatform(NativeThemePalette.Brand()).ToArgb())!
            .SetContentIntent(pending)!
            .SetAutoCancel(true)!
            .SetOnlyAlertOnce(true)!
            .SetSilent(true)!;
    }

    private static MobilePushPermission State()
    {
        var context = Platform.AppContext;
        if (AndroidX.Core.App.NotificationManagerCompat.From(context)!.AreNotificationsEnabled()) return MobilePushPermission.Allowed;
        // Before Android 13 there's no prompt: off means it was turned off in the phone's settings.
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return MobilePushPermission.Blocked;
        if (!Preferences.Default.Get(AskedKey, false)) return MobilePushPermission.NotAsked;
        // Refused once, Android still asks again; refused twice, only the phone's settings can turn it on.
        return Permissions.ShouldShowRationale<Permissions.PostNotifications>() ? MobilePushPermission.NotAsked : MobilePushPermission.Blocked;
    }

    private static bool _channels;
    private static void EnsureChannels(Android.Content.Context context)
    {
        if (_channels || !OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        if (context.GetSystemService(Android.Content.Context.NotificationService) is not Android.App.NotificationManager manager) return;
        foreach (var info in NotificationPush.Channels)
        {
            var channel = new Android.App.NotificationChannel(info.Id, info.Name,
                info.Interrupts ? Android.App.NotificationImportance.High : Android.App.NotificationImportance.Default) { Description = info.Description };
            // No lock-screen override on the channel: each notification's own (private, with a headline-only public
            // version) and the phone's privacy setting decide.
            manager.CreateNotificationChannel(channel);
        }
        _channels = true;
    }
#else
    private static MobilePushPermission State() => MobilePushPermission.Unsupported;
#endif
}
