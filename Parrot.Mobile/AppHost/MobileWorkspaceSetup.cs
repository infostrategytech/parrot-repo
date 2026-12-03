namespace Parrot.Mobile.AppHost;

public enum MobileWorkspaceSetupProblem { None, NameRequired, Offline, Unavailable, Unexpected, LogoNotSaved }

/// <summary>
/// The last step of creating an account (the web's "Welcome to yára", WorkspaceWelcome): the business's name, and its
/// logo if there is one to hand. A real adapter uses the existing workspace setup calls (IWorkspaceSetupService on the
/// web) to name the existing first workspace, not to create a duplicate.
/// </summary>
public interface IMobileWorkspaceSetup
{
    bool Available { get; }
    Task<MobileWorkspaceSetupProblem> CreateAsync(string businessName, ReadOnlyMemory<byte>? logo, string? logoContentType, CancellationToken cancellationToken);
}

public sealed class UnavailableMobileWorkspaceSetup : IMobileWorkspaceSetup
{
    public bool Available => false;
    public Task<MobileWorkspaceSetupProblem> CreateAsync(string businessName, ReadOnlyMemory<byte>? logo, string? logoContentType, CancellationToken cancellationToken) =>
        Task.FromResult(MobileWorkspaceSetupProblem.Unavailable);
}
