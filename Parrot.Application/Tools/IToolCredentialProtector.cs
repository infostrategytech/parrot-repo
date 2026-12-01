namespace Parrot.Application.Tools;

/// <summary>Encrypts tool tokens at rest, and seals the sign-in state that travels through the provider.</summary>
public interface IToolCredentialProtector
{
    string Protect(string value);

    /// <summary>Throws CryptographicException if it can't be read (altered, or the key ring changed).</summary>
    string Unprotect(string protectedValue);

    /// <summary>Seals the state so it can't be read or altered, and stops being accepted after <paramref name="lifetime"/>.</summary>
    string ProtectState(string value, TimeSpan lifetime);

    /// <summary>Throws CryptographicException if it was altered or has expired.</summary>
    string UnprotectState(string protectedState);
}
