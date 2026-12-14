using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;

namespace Parrot.Mobile.Components.Features.Overview;

public partial class OverviewPage
{
    [Inject] private MobileHostState Host { get; set; } = default!;

    // The Mist sheet runs up behind the status bar while the Overview is open.
    protected override void OnInitialized() => Host.SetTopTint("mist");

    public void Dispose() => Host.SetTopTint(null);
}
