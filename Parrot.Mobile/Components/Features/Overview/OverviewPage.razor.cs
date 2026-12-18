using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.Components.Features.Overview;

public partial class OverviewPage
{
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private IMobilePush Push { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;

    // The Mist sheet runs up behind the status bar while the Overview is open.
    protected override void OnInitialized() => Host.SetTopTint("mist");

    // Signing in to an account made elsewhere never passes the sign-up step that offers notifications, and Android 13+
    // keeps them off until asked: no permission, so no push token, so no push at all. The first time in, the same page
    // offers them, with its reasons; once only, whatever the answer (Settings › Notifications turns them on later).
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || !Push.Available || MobileNotificationOffer.Offered) return;
        if (await Push.PermissionAsync() == MobilePushPermission.NotAsked) Nav.NavigateTo(MobileRoutes.AllowNotifications);
        else MobileNotificationOffer.MarkOffered();
    }

    public void Dispose() => Host.SetTopTint(null);
}
