using Parrot.Web.Features.Dashboard.Channels.Models;

namespace Parrot.Mobile.AppHost;

/// <summary>The Overview's origin marker (used in every build) and, in demo builds only, its stage previews.</summary>
internal static class MobileOverviewPreview
{
    public static bool Enabled => false;
    // Where things opened from the Overview return to. B is the Overview for everyone now (designer, 13 December 2026).
    public const string Route = MobileRoutes.Overview;
    public const string Origin = "overview-concept";
    public static readonly (string Key, string Label)[] Scenarios =
    [
        ("new", "First visit"), ("connected", "Channel connected"), ("draft", "Agent created"),
        ("busy", "Busy day"), ("quiet", "Caught up"), ("reconnect", "Channel disconnected")
    ];

    public static string From(string route) => $"{route}{(route.Contains('?') ? '&' : '?')}from={Origin}";
    // Project the same example on Overview and its Channels shortcut. A completed setup wins.
    public static BusinessChannel PreviewConnection(BusinessChannel channel) =>
        channel.Id == ChannelId.Whatsapp && channel.Status == ChannelStatus.NotConnected &&
        channel.Setup.Stage != EmbeddedStage.ReadyToTest
            ? channel with { Status = ChannelStatus.Disconnected }
            : channel;

    public static bool IsOrigin(string address) =>
        new Uri(address).Query.TrimStart('?').Split('&').Contains($"from={Origin}", StringComparer.Ordinal);
}
