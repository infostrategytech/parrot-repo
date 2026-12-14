using System.Globalization;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>Connecting Cal.com (cloud) with Parrot's Cal.com OAuth client. After sign-in the owner chooses which
/// services (event types) the agent may book.</summary>
public sealed class CalComConnector(
    ICalComOAuthClient oauth, ICalComClient calCom, IOptions<CalComSettings> options, IAppLogger<CalComConnector> logger) : IToolConnector
{
    public const string SignInFirst = "Sign in with Cal.com first, then save.";

    private const string AuthorizeUrlBase = "https://app.cal.com/auth/oauth2/authorize";

    public string ToolId => ToolCatalog.CalCom;

    // Cal.com refuses a code_verifier from a client that sends its secret (checked against its token endpoint,
    // 14 December 2026). The sealed state still binds the sign-in to this person and workspace.
    public bool UsesPkce => false;

    public string? Missing() => options.Value.Missing();

    public string AuthorizeUrl(string state, string? codeChallenge) => ToolSetupService.Url(AuthorizeUrlBase,
    [
        ("client_id", options.Value.ClientId!),
        ("redirect_uri", options.Value.RedirectUri),
        ("response_type", "code"),
        ("scope", CalComSettings.Scopes),
        ("state", state),
    ]);

    public async Task<ToolGrant?> ExchangeAsync(string workspaceId, Guid connectionId, string code, string? verifier, CancellationToken ct)
    {
        CalComGrant grant;
        try
        {
            grant = await oauth.ExchangeCodeAsync(code, options.Value.RedirectUri, ct);
        }
        catch (CalComOAuthException ex)
        {
            logger.LogWarning(ex, "Cal.com sign-in not completed: Cal.com refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }

        // Read the account and its services now, so the connect window can show them to choose from.
        CalComUser user;
        IReadOnlyList<CalComEventType> eventTypes;
        try
        {
            user = await calCom.GetCurrentUserAsync(grant.AccessToken, ct);
            eventTypes = await calCom.GetEventTypesAsync(grant.AccessToken, user.Username, ct);
        }
        catch (CalComException ex)
        {
            logger.LogWarning(ex, "Cal.com sign-in not completed: couldn't read account details. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure} Scopes={Scopes}",
                workspaceId, connectionId, ex.Failure, string.Join(' ', grant.Scopes));
            return null;
        }

        CalComConnectionSettings settings = new()
        {
            Username = user.Username,
            TimeZone = user.TimeZone,
            EventTypes = [.. eventTypes.Select(eventType => new CalComStoredEventType
            {
                Id = eventType.Id.ToString(CultureInfo.InvariantCulture),
                Slug = eventType.Slug,
                Name = eventType.Name,
                BookingUrl = eventType.BookingUrl,
                DurationMinutes = eventType.DurationMinutes,
                Hidden = eventType.Hidden,
            })],
            Pending = true,
        };

        logger.LogInformation("Cal.com signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} EventTypes={EventTypeCount} Scopes={Scopes}",
            workspaceId, connectionId, eventTypes.Count, string.Join(' ', grant.Scopes));
        string accountName = string.IsNullOrWhiteSpace(user.Email) ? user.Username : user.Email;
        return new ToolGrant(accountName, ["check-availability", "create-bookings"], grant.RefreshToken, settings.ToJson());
    }

    // The choice carries Cal.com's event type ids.
    public string? Confirm(ToolConnection connection, IReadOnlyList<string>? selected)
    {
        CalComConnectionSettings? pending = CalComConnectionSettings.TryParse(connection.SettingsJson);
        if (pending is null || connection.RefreshTokenEncrypted is null)
        {
            throw new ValidationException(SignInFirst);
        }

        HashSet<string> chosen = [.. selected ?? []];
        List<CalComStoredEventType> kept = [.. pending.EventTypes.Where(eventType => chosen.Contains(eventType.Id))];
        if (kept.Count == 0)
        {
            throw new ValidationException(ToolSetupService.ChooseService);
        }

        return new CalComConnectionSettings { Username = pending.Username, TimeZone = pending.TimeZone, EventTypes = kept, Pending = false }.ToJson();
    }

    public (IReadOnlyList<ToolResourceResponse> Resources, bool BooksInChat) Describe(ToolConnection connection)
    {
        CalComConnectionSettings? settings = CalComConnectionSettings.TryParse(connection.SettingsJson);
        IReadOnlyList<ToolResourceResponse> resources = settings is not null
            ? [.. settings.EventTypes.Select(eventType => new ToolResourceResponse(eventType.Id, eventType.Name, false, eventType.Hidden, false, $"{eventType.DurationMinutes} min"))]
            : [];
        return (resources, false);
    }
}
