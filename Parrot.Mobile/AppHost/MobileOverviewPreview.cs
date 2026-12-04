namespace Parrot.Mobile.AppHost;

/// <summary>Internal comparison routes. No public deep link or production Overview change.</summary>
internal static class MobileOverviewPreview
{
    public static bool Enabled => false;
    public const string Route = MobileRoutes.Overview + "?concept=b";
    public const string Origin = "overview-concept";

    public static string From(string route) => $"{route}{(route.Contains('?') ? '&' : '?')}from={Origin}";
    public static bool IsOrigin(string address) =>
        new Uri(address).Query.TrimStart('?').Split('&').Contains($"from={Origin}", StringComparer.Ordinal);
}
