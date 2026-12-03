namespace Parrot.Mobile.AppHost;

/// <summary>Read-only package identity supplied by the host, not a second version maintained by the UI.</summary>
public sealed record MobileAppVersion(string Version, string Build);
