using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>Connecting Calendly with the workspace's own Calendly client. After sign-in the owner chooses which event
/// types the agent may offer.</summary>
public sealed class CalendlyConnector(
    ICalendlyOAuthClient oauth, ICalendlyClient calendly, IOptions<CalendlySettings> options, IAppLogger<CalendlyConnector> logger) : IToolConnector
{
    public const string SignInFirst = "Sign in with Calendly first, then save.";

    private const string AuthorizeUrlBase = "https://auth.calendly.com/oauth/authorize";

    public string ToolId => ToolCatalog.Calendly;

    public bool UsesPkce => false;

    public string? Missing() => options.Value.Missing();

    public string AuthorizeUrl(string state, string? codeChallenge) => ToolSetupService.Url(AuthorizeUrlBase,
    [
        ("client_id", options.Value.ClientId!),
        ("redirect_uri", options.Value.RedirectUri),
        ("response_type", "code"),
        ("state", state),
    ]);

    public async Task<ToolGrant?> ExchangeAsync(string workspaceId, Guid connectionId, string code, string? verifier, CancellationToken ct)
    {
        CalendlyGrant grant;
        try
        {
            grant = await oauth.ExchangeCodeAsync(code, options.Value.RedirectUri, ct);
        }
        catch (CalendlyOAuthException ex)
        {
            logger.LogWarning(ex, "Calendly sign-in not completed: Calendly refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }

        // Read the account and its event types now, so the connect window can show them to choose from.
        CalendlyUser user;
        IReadOnlyList<CalendlyEventType> eventTypes;
        try
        {
            user = await calendly.GetCurrentUserAsync(grant.AccessToken, ct);
            eventTypes = await calendly.GetEventTypesAsync(grant.AccessToken, user.Uri, ct);
        }
        catch (CalendlyException ex)
        {
            logger.LogWarning(ex, "Calendly sign-in not completed: couldn't read account details. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return null;
        }

        // Whether this plan makes scheduling links, shown on the Tools page; booking always tries and falls back anyway.
        bool booksInChat = await ProbeSchedulingLinksAsync(grant.AccessToken, eventTypes, ct);
        CalendlyConnectionSettings settings = new()
        {
            UserUri = user.Uri,
            EventTypes = [.. eventTypes.Select(et => new CalendlyStoredEventType
            {
                Uri = et.Uri,
                Name = et.Name,
                SchedulingUrl = et.SchedulingUrl,
                DurationMinutes = et.DurationMinutes,
                Active = et.Active,
                Hidden = et.Hidden,
                Paid = et.Paid,
            })],
            BooksInChat = booksInChat,
            Pending = true,
        };

        logger.LogInformation("Calendly signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} EventTypes={EventTypeCount} BooksInChat={BooksInChat}",
            workspaceId, connectionId, eventTypes.Count, booksInChat);
        return new ToolGrant(user.Email, ["check-availability", "create-bookings"], grant.RefreshToken, settings.ToJson());
    }

    public string? Confirm(ToolConnection connection, IReadOnlyList<string>? selected)
    {
        CalendlyConnectionSettings? pending = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
        if (pending is null || connection.RefreshTokenEncrypted is null)
        {
            throw new ValidationException(SignInFirst);
        }

        HashSet<string> chosen = [.. selected ?? []];
        List<CalendlyStoredEventType> kept = [.. pending.EventTypes.Where(et => chosen.Contains(et.Uri))];
        if (kept.Count == 0)
        {
            throw new ValidationException(ToolSetupService.ChooseService);
        }

        return new CalendlyConnectionSettings { UserUri = pending.UserUri, EventTypes = kept, BooksInChat = pending.BooksInChat, Pending = false }.ToJson();
    }

    public (IReadOnlyList<ToolResourceResponse> Resources, bool BooksInChat) Describe(ToolConnection connection)
    {
        CalendlyConnectionSettings? settings = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
        IReadOnlyList<ToolResourceResponse> resources = settings is not null
            ? [.. settings.EventTypes.Select(et => new ToolResourceResponse(et.Uri, et.Name, false, et.Hidden, et.Paid, $"{et.DurationMinutes} min"))]
            : [];
        return (resources, settings?.BooksInChat ?? false);
    }

    private async Task<bool> ProbeSchedulingLinksAsync(string accessToken, IReadOnlyList<CalendlyEventType> eventTypes, CancellationToken ct)
    {
        CalendlyEventType? first = eventTypes.FirstOrDefault(et => et.Active && !et.Hidden);
        if (first is null) return false;
        try
        {
            await calendly.CreateSchedulingLinkAsync(accessToken, first.Uri, ct);
            return true;
        }
        catch (CalendlyException ex) when (ex.Failure == CalendlyFailure.PlanNotSupported)
        {
            return false;
        }
        catch (CalendlyException)
        {
            // Network trouble or another error: don't hold it against the account; assume it can.
            return true;
        }
    }
}
