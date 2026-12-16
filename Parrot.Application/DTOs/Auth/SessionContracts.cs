using System.ComponentModel;

namespace Parrot.Application.DTOs.Auth;

/// <summary>POST /api/auth/refresh.</summary>
public sealed record RefreshRequest(
    [property: Description("The refreshToken from the last sign-in or refresh.")]
    string? RefreshToken);

/// <summary>A device or browser signed in to the account.</summary>
public sealed record SessionResponse(
    Guid Id,
    [property: Description("web, mobile or unknown.")]
    string Client,
    [property: Description("What the device called itself, e.g. \"Pixel 8\"; null when it didn't say.")]
    string? DeviceName,
    [property: Description("Where it was last used from.")]
    string? IpAddress,
    DateTime SignedInAt,
    DateTime LastUsedAt,
    [property: Description("When it signs itself out if it isn't used before then.")]
    DateTime ExpiresAt,
    [property: Description("True for the session making this request.")]
    bool Current);

/// <summary>How many sessions were signed out.</summary>
public sealed record SignedOutResponse(int SignedOut);

/// <summary>POST /api/auth/device-login and POST /api/auth/devices/forget.</summary>
public sealed record DeviceTokenRequest(
    [property: Description("The deviceToken POST /api/auth/devices gave this phone.")]
    string? DeviceToken);

/// <summary>PUT /api/auth/push-token.</summary>
public sealed record PushTokenRequest(
    [property: Description("The Firebase Cloud Messaging token the phone's Firebase gave it.")]
    string? Token);

/// <summary>A phone trusted for fingerprint log-in.</summary>
public sealed record TrustedDeviceResponse(
    Guid DeviceId,
    [property: Description("Keep it in the phone's secure storage, behind its fingerprint check; it is shown only this once.")]
    string DeviceToken,
    [property: Description("When it ends unless it's used to log in before then; each log-in moves it on.")]
    DateTime ExpiresAt);
