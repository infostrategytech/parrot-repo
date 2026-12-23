using Android.Content;
using Parrot.Mobile.AppHost;
using Parrot.Mobile.PlatformServices;

namespace Parrot.Mobile;

/// <summary>
/// An answer typed into an agent-question notification, or a reply or Mark as read on a customer's message in a chat
/// you've taken over (designer, 21 December 2026). Android hands it here without
/// opening yára: the notification shows the answer under the question at once ("Sending your answer…"), and the app
/// sends it through the chat's own Answer, then says whether it went (MobileNotificationDelivery).
/// </summary>
[BroadcastReceiver(Exported = false)]
public sealed class PushAnswerReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null || NativeMobilePush.ReadAction(intent) is not { } reply) return;
        // Mark as read and Return to Kora take it off at once; the result follows.
        if (reply.MarkRead || reply.ReturnToAgent) NativeMobilePush.Dismiss(context, reply.GroupKey);
        else NativeMobilePush.ShowSending(context, reply);
        MobilePushAnswers.Post(reply);
    }
}
