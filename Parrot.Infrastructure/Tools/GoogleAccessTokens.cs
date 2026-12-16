using Microsoft.Extensions.Caching.Memory;
using Parrot.Application.Logging;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Parrot.Infrastructure.Tools;

/// <summary>Google access tokens, held for most of Google's hour (AccessTokenCache). A refresh logs what the grant allows.</summary>
public sealed class GoogleAccessTokens(IGoogleOAuthClient oauth, IToolCredentialProtector protector, IMemoryCache cache, IAppLogger<GoogleAccessTokens> logger)
    : IGoogleAccessTokens
{
    private readonly AccessTokenCache _held = new(cache, "google", ToolMetrics.AccessTokens);

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct) => _held.GetAsync(connection, () => RefreshAsync(connection), ct);

    public void Forget(ToolConnection connection) => _held.Forget(connection);

    // Bounded by the Google client's timeout, so it needs no cancellation token of its own.
    private async Task<(string, TimeSpan)> RefreshAsync(ToolConnection connection)
    {
        GoogleAccessToken token = await oauth.RefreshAsync(protector.Unprotect(connection.RefreshTokenEncrypted!), CancellationToken.None);
        LogScopes(connection, token.Scopes);
        return (token.Token, token.Lifetime);
    }

    // Once per refresh (about hourly per connection), so live shows whether a connection's grant can do what the agent
    // asks of it. Scope names are public URLs, not secrets.
    private void LogScopes(ToolConnection connection, IReadOnlyList<string> scopes)
    {
        const string Message = "Google Calendar token refreshed. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Scopes={Scopes} CanCreateEvents={CanCreateEvents} CanCheckAvailability={CanCheckAvailability}";
        string granted = scopes.Count > 0 ? string.Join(' ', scopes) : "(not given)";
        bool canCreateEvents = GoogleCalendarScopes.CanCreateEvents(scopes);
        bool canCheckAvailability = GoogleCalendarScopes.CanCheckAvailability(scopes);
        if (canCreateEvents && canCheckAvailability)
        {
            logger.LogInformation(Message, connection.WorkspaceId, connection.Id, granted, canCreateEvents, canCheckAvailability);
        }
        else
        {
            logger.LogWarning(Message, connection.WorkspaceId, connection.Id, granted, canCreateEvents, canCheckAvailability);
        }
    }
}
