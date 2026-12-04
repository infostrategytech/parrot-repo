namespace Parrot.Mobile.AppHost;

/// <summary>Customer-facing identity; internal namespaces and bundle IDs stay compatible.</summary>
public static class MobileBrand
{
    public const string Name = "yára";

    public static string PageTitle(string page) => $"{page} · {Name}";
}
