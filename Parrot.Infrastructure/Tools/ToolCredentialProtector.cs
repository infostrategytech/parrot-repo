using Microsoft.AspNetCore.DataProtection;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

// ASP.NET Data Protection, as for the channel tokens; its purpose strings keep tool tokens and sign-in states on
// their own keys, apart from each other and from the channels.
public sealed class ToolCredentialProtector(IDataProtectionProvider provider) : IToolCredentialProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("Parrot.Tools.Credentials.v1");
    private readonly ITimeLimitedDataProtector _state = provider.CreateProtector("Parrot.Tools.OAuthState.v1").ToTimeLimitedDataProtector();

    public string Protect(string value) => _protector.Protect(value);

    public string Unprotect(string protectedValue) => _protector.Unprotect(protectedValue);

    public string ProtectState(string value, TimeSpan lifetime) => _state.Protect(value, lifetime);

    public string UnprotectState(string protectedState) => _state.Unprotect(protectedState);
}
