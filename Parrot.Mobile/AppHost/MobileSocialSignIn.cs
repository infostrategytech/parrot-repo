namespace Parrot.Mobile.AppHost;

public enum MobileSocialProvider { Google, Facebook }
public enum MobileSocialIntent { SignIn, CreateAccount }

/// <summary>A real adapter must complete and validate the external provider flow before it returns a session.
/// A null result means the user cancelled. No app link, browser URL or credential enters the UI.</summary>
public interface IMobileSocialSignIn
{
    bool IsAvailable(MobileSocialProvider provider);
    Task<MobileSignInResult?> ContinueAsync(MobileSocialProvider provider, MobileSocialIntent intent, CancellationToken cancellationToken);
}

/// <summary>Separate marker for the explicitly disclosed, local-only handoff.</summary>
public interface IMobileSocialSignInPreview { }

public sealed class UnavailableMobileSocialSignIn : IMobileSocialSignIn
{
    public bool IsAvailable(MobileSocialProvider provider) => false;
    public Task<MobileSignInResult?> ContinueAsync(MobileSocialProvider provider, MobileSocialIntent intent, CancellationToken cancellationToken) =>
        Task.FromResult<MobileSignInResult?>(new(null, MobileSignInProblem.Unavailable));
}
