using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using Parrot.Web.Features.Auth.Models;

namespace Parrot.Web.Services;

public class TokenStorageService
{
    private const string StorageKey = "auth";
    private readonly ProtectedLocalStorage _localStorage;
    public bool LastLoadExpired { get; private set; }

    public TokenStorageService(ProtectedLocalStorage localStorage)
    {
        _localStorage = localStorage;
    }

    public async Task SaveAsync(AuthResponse auth)
    {
        // A session handed back without a refresh token (a workspace switch) keeps the stored one.
        if (string.IsNullOrEmpty(auth.RefreshToken))
        {
            try
            {
                ProtectedBrowserStorageResult<AuthResponse> stored = await _localStorage.GetAsync<AuthResponse>(StorageKey);
                if (stored.Success) auth.CarryRefreshFrom(stored.Value);
            }
            catch (System.Security.Cryptography.CryptographicException) { }
        }

        await _localStorage.SetAsync(StorageKey, auth);
    }

    public async Task<AuthResponse?> LoadAsync()
    {
        LastLoadExpired = false;
        try
        {
            ProtectedBrowserStorageResult<AuthResponse> result =
                await _localStorage.GetAsync<AuthResponse>(StorageKey);

            if (!result.Success || result.Value is null)
                return null;

            // An expired session token is kept while its refresh token can renew it (Routes renews it at once);
            // with nothing to renew it, it's discarded.
            if (result.Value.ExpiresAt <= DateTime.UtcNow && !result.Value.CanRenew)
            {
                LastLoadExpired = true;
                await ClearAsync();
                return null;
            }

            return result.Value;
        }
        catch
        {
            return null;
        }
    }

    public async Task ClearAsync()
    {
        await _localStorage.DeleteAsync(StorageKey);
    }
}
