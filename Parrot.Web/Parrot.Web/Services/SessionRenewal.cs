using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Parrot.Web.Features.Auth.Models;
using Parrot.Web.Features.Auth.State;

namespace Parrot.Web.Services;

/// <summary>
/// Keeps the browser signed in: trades the refresh token for a new session token (api/auth/refresh) before the
/// short-lived one runs out, and when the API refuses a token. One trade at a time per tab. When another tab got there
/// first (the refresh token it holds has already been traded), the session that tab saved is taken up instead.
/// </summary>
public sealed class SessionRenewal(AuthState auth, TokenStorageService storage, IHttpClientFactory clients, ILogger<SessionRenewal> logger)
{
    public const string ApiClient = "parrot-api-auth";

    /// <summary>Renewed this long before the session token would run out.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Whether the current session token is about to run out (or has) and can be renewed.</summary>
    public bool IsDue => auth.CurrentUser is { CanRenew: true } user && user.ExpiresAt - DateTime.UtcNow <= Ahead;

    /// <summary>A fresh session token, when one can be had. False: the session has ended and the person signs in again.</summary>
    public async Task<bool> RenewAsync(CancellationToken cancellationToken = default)
    {
        AuthResponse? before = auth.CurrentUser;
        if (before is not { CanRenew: true }) return false;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Renewed while this call waited.
            if (auth.CurrentUser is { } now && now.RefreshToken != before.RefreshToken && now.ExpiresAt > DateTime.UtcNow + Ahead) return true;

            using HttpResponseMessage response = await clients.CreateClient(ApiClient)
                .PostAsJsonAsync("api/auth/refresh", new { refreshToken = before.RefreshToken }, cancellationToken);
            if (response.IsSuccessStatusCode && await response.Content.ReadFromJsonAsync<AuthResponse>(cancellationToken) is { Token.Length: > 0 } renewed)
            {
                await storage.SaveAsync(renewed);
                auth.SetUser(renewed);
                return true;
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Another tab of the same browser may have traded this refresh token a moment ago: take up its session.
                AuthResponse? stored = await storage.LoadAsync();
                if (stored is { } other && other.RefreshToken != before.RefreshToken && other.UserId == before.UserId && other.ExpiresAt > DateTime.UtcNow)
                {
                    auth.SetUser(other);
                    return true;
                }

                return false;
            }

            // The API couldn't be reached or failed: the session may well still stand, so keep it and try again later.
            logger.LogWarning("Session renewal failed with {Status}; keeping the session for now.", (int)response.StatusCode);
            return auth.IsAuthenticated;
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Session renewal couldn't reach the API; keeping the session for now.");
            return auth.IsAuthenticated;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Signs this browser's session out on the API (best effort: the browser forgets it either way).</summary>
    public async Task SignOutAsync()
    {
        if (auth.CurrentUser is not { Token.Length: > 0 } user) return;
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "api/auth/logout");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
            using HttpResponseMessage _ = await clients.CreateClient(ApiClient).SendAsync(request);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Couldn't sign the session out on the API; it ends when it expires.");
        }
    }
}
