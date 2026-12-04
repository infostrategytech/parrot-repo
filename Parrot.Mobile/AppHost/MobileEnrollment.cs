namespace Parrot.Mobile.AppHost;

public enum MobileEnrollmentProblem { None, InvalidDetails, AlreadyRegistered, InvalidCode, ExpiredCode, Wait, Offline, Unavailable, Unexpected }

public sealed record MobileEnrollmentResult(MobileEnrollmentProblem Problem = MobileEnrollmentProblem.None,
    MobileSignInResult? Session = null);

/// <summary>The native frontend boundary for register, verify email and resend. The app never sends mail itself.</summary>
public interface IMobileEnrollment
{
    bool Available { get; }
    Task<MobileEnrollmentResult> RegisterAsync(string email, string password, string confirmation, CancellationToken cancellationToken);
    Task<MobileEnrollmentResult> VerifyAsync(string email, string code, CancellationToken cancellationToken);
    Task<MobileEnrollmentResult> ResendAsync(string email, CancellationToken cancellationToken);
}

public interface IMobileDemoVerification
{
    string? PreviewCode { get; }
}

public sealed class UnavailableMobileEnrollment : IMobileEnrollment
{
    public bool Available => false;
    private static Task<MobileEnrollmentResult> Unavailable() => Task.FromResult(new MobileEnrollmentResult(MobileEnrollmentProblem.Unavailable));
    public Task<MobileEnrollmentResult> RegisterAsync(string email, string password, string confirmation, CancellationToken cancellationToken) => Unavailable();
    public Task<MobileEnrollmentResult> VerifyAsync(string email, string code, CancellationToken cancellationToken) => Unavailable();
    public Task<MobileEnrollmentResult> ResendAsync(string email, CancellationToken cancellationToken) => Unavailable();
}

/// <summary>Only the pending email survives the route change. Nothing is persisted on the device.</summary>
public sealed class MobileEnrollmentDraft
{
    public string? Email { get; set; }
    public bool FromSignIn { get; set; }
    public string? SignInPrefill { get; set; }
}
