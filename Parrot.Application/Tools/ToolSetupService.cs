using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// Connecting a workspace's tools (Google Calendar, Calendly and Cal.com). Nothing is kept between starting and the provider's
/// answer: the sign-in's state is sealed (connection, workspace, the person who started it and a PKCE verifier for Google)
/// and travels through the provider, so any API instance can finish it. A sign-in finished by anyone else, in any other
/// workspace, is refused before the provider's code is used. Tokens are encrypted before they're stored. Nothing is
/// revoked at Google: revoking ends the account's whole grant to the client (login's too).
/// </summary>
public sealed class ToolSetupService(
    IToolConnectionRepository connections,
    IToolCredentialProtector protector,
    IGoogleOAuthClient google,
    ICalendlyOAuthClient calendlyOAuth,
    ICalendlyClient calendlyApi,
    ICalComOAuthClient calComOAuth,
    ICalComClient calComApi,
    IOptions<GoogleCalendarSettings> googleSettings,
    IOptions<CalendlySettings> calendlySettings,
    IOptions<CalComSettings> calComSettings,
    TimeProvider clock,
    IAppLogger<ToolSetupService> logger,
    Parrot.Application.Audit.IAuditTrail? audit = null)
{
    public const string EventsScope = "https://www.googleapis.com/auth/calendar.events";
    public const string NotAvailable = "Connecting this tool isn't available yet.";
    public const string SignInFirst = "Sign in with Google first, then save.";
    public const string CalendlySignInFirst = "Sign in with Calendly first, then save.";
    public const string CalendlyChooseService = "Choose at least one service your agent can book.";
    public const string CalComSignInFirst = "Sign in with Cal.com first, then save.";

    public const string Allowed = "allowed";
    public const string Refused = "refused";
    public const string Expired = "expired";

    public static readonly TimeSpan SignInLifetime = TimeSpan.FromMinutes(15);

    private const string GoogleAuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string CalendlyAuthorizeUrl = "https://auth.calendly.com/oauth/authorize";
    private const string CalComAuthorizeUrl = "https://app.cal.com/auth/oauth2/authorize";

    private static readonly ToolResourceResponse MainCalendar = new("primary", "Main calendar", true);

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<ToolSetupResponse> BeginAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        return request.ToolId switch
        {
            ToolCatalog.GoogleCalendar => await BeginGoogleCalendarAsync(workspaceId, userId, request, ct),
            ToolCatalog.Calendly => await BeginCalendlyAsync(workspaceId, userId, request, ct),
            ToolCatalog.CalCom => await BeginCalComAsync(workspaceId, userId, request, ct),
            _ => throw new ValidationException(NotAvailable),
        };
    }

    public async Task<ToolSignInResponse> CompleteAsync(string workspaceId, string? userId, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (!TryOpenState(request.State, out SignIn signIn))
        {
            return new ToolSignInResponse(Guid.Empty, Expired);
        }

        return signIn.ToolId switch
        {
            ToolCatalog.GoogleCalendar => await CompleteGoogleCalendarAsync(workspaceId, userId, signIn, request, ct),
            ToolCatalog.Calendly => await CompleteCalendlyAsync(workspaceId, userId, signIn, request, ct),
            ToolCatalog.CalCom => await CompleteCalComAsync(workspaceId, userId, signIn, request, ct),
            _ => new ToolSignInResponse(signIn.ConnectionId, Refused),
        };
    }

    public async Task<ToolSetupResponse> GetAsync(string workspaceId, Guid setupId, CancellationToken ct) =>
        ToSetup(await FindAsync(workspaceId, setupId, ct), null);

    public async Task<ToolConnectionResponse> ConfigureAsync(string workspaceId, string? userId, Guid setupId, ConfigureToolRequest request, CancellationToken ct)
    {
        ToolConnection connection = await FindAsync(workspaceId, setupId, ct);

        if (connection.ToolId == ToolCatalog.GoogleCalendar)
        {
            if (connection.RefreshTokenEncrypted is null)
            {
                throw new ValidationException(SignInFirst);
            }
        }
        else if (connection.ToolId == ToolCatalog.Calendly)
        {
            CalendlyConnectionSettings? pending = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
            if (pending is null || connection.RefreshTokenEncrypted is null)
            {
                throw new ValidationException(CalendlySignInFirst);
            }

            // Filter the stored event types to only those the workspace chose; at least one is required.
            List<string> selected = [.. (request.SelectedServiceUris ?? [])];
            List<CalendlyStoredEventType> kept = [.. pending.EventTypes.Where(et => selected.Contains(et.Uri))];
            if (kept.Count == 0)
            {
                throw new ValidationException(CalendlyChooseService);
            }

            CalendlyConnectionSettings confirmed = new()
            {
                UserUri = pending.UserUri,
                EventTypes = kept,
                BooksInChat = pending.BooksInChat,
                Pending = false,
            };

            if (!await connections.TrySaveSettingsAsync(workspaceId, setupId, confirmed.ToJson(), request.ExpectedRevision, Now, ct))
            {
                throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
            }

            // Re-read with the bumped revision before connecting.
            connection = await FindAsync(workspaceId, setupId, ct);
            request = request with { ExpectedRevision = connection.Revision };
        }
        else if (connection.ToolId == ToolCatalog.CalCom)
        {
            CalComConnectionSettings? pending = CalComConnectionSettings.TryParse(connection.SettingsJson);
            if (pending is null || connection.RefreshTokenEncrypted is null)
            {
                throw new ValidationException(CalComSignInFirst);
            }

            // SelectedServiceUris carries Cal.com's event type ids here.
            HashSet<string> selected = [.. (request.SelectedServiceUris ?? [])];
            List<CalComStoredEventType> kept = [.. pending.EventTypes.Where(eventType => selected.Contains(eventType.Id))];
            if (kept.Count == 0)
            {
                throw new ValidationException(CalendlyChooseService);
            }

            CalComConnectionSettings confirmed = new()
            {
                Username = pending.Username,
                TimeZone = pending.TimeZone,
                EventTypes = kept,
                Pending = false,
            };

            if (!await connections.TrySaveSettingsAsync(workspaceId, setupId, confirmed.ToJson(), request.ExpectedRevision, Now, ct))
            {
                throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
            }

            connection = await FindAsync(workspaceId, setupId, ct);
            request = request with { ExpectedRevision = connection.Revision };
        }

        if (!await connections.TryConnectAsync(workspaceId, setupId, request.ExpectedRevision, userId, Now, ct))
        {
            throw new ConflictException(WorkspaceToolsService.ConnectionChanged);
        }

        logger.LogInformation("Tool connected. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId} UserId={UserId}",
            workspaceId, setupId, connection.ToolId, userId);
        ToolConnection connected = await FindAsync(workspaceId, setupId, ct);
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, Parrot.Application.Audit.AuditActions.ToolConnected,
                ToolCatalog.DisplayName(connected.ToolId, connected.AccountName), ct: ct);
        }

        return WorkspaceToolsService.ToResponse(connected);
    }

    // ── Google Calendar ──────────────────────────────────────────────────────

    private async Task<ToolSetupResponse> BeginGoogleCalendarAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        if (!googleSettings.Value.IsConfigured)
        {
            logger.LogInformation("Tool sign-in not started: it can't be connected on this server. WorkspaceId={WorkspaceId} ToolId={ToolId} Reason={Reason}",
                workspaceId, request.ToolId, googleSettings.Value.Missing());
            throw new ValidationException(NotAvailable);
        }

        ToolConnection connection = await connections.GetOrAddAsync(workspaceId, ToolCatalog.GoogleCalendar, Now, ct);
        if (request.ConnectionId is { } asked && asked != connection.Id)
        {
            throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);
        }

        if (!request.SignInAgain && connection.Status == ToolConnectionStatus.Connected && connection.RefreshTokenEncrypted is not null)
        {
            return ToSetup(connection, null);
        }

        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        string state = protector.ProtectState(string.Join('|', ToolCatalog.GoogleCalendar, connection.Id.ToString("N"), workspaceId, userId ?? string.Empty, verifier), SignInLifetime);
        string challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        GoogleCalendarSettings gs = googleSettings.Value;
        string url = GoogleAuthorizeUrl + "?" + string.Join('&', new (string Key, string Value)[]
        {
            ("client_id", gs.ClientId!),
            ("redirect_uri", gs.RedirectUri),
            ("response_type", "code"),
            ("scope", $"openid email {EventsScope}"),
            ("access_type", "offline"),
            ("prompt", "select_account consent"),
            ("state", state),
            ("code_challenge", challenge),
            ("code_challenge_method", "S256"),
        }.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

        logger.LogInformation("Google Calendar sign-in started. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        return ToSetup(connection, url);
    }

    private async Task<ToolSignInResponse> CompleteGoogleCalendarAsync(string workspaceId, string? userId, SignIn signIn, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (signIn.WorkspaceId != workspaceId || signIn.UserId != (userId ?? string.Empty))
        {
            logger.LogWarning("Google Calendar sign-in finished by someone other than who started it; refused. WorkspaceId={WorkspaceId} StartedInWorkspaceId={StartedInWorkspaceId}",
                workspaceId, signIn.WorkspaceId);
            return new ToolSignInResponse(Guid.Empty, Refused);
        }

        Guid connectionId = signIn.ConnectionId;
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrEmpty(request.Code))
        {
            logger.LogInformation("Google Calendar sign-in declined. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Error={Error}", workspaceId, connectionId, request.Error?.Length > 64 ? request.Error[..64] : request.Error);
            return new ToolSignInResponse(connectionId, Refused);
        }

        GoogleGrant grant;
        try
        {
            grant = await google.ExchangeCodeAsync(request.Code, signIn.Verifier, googleSettings.Value.RedirectUri, ct);
        }
        catch (GoogleOAuthException ex)
        {
            logger.LogWarning(ex, "Google Calendar sign-in not completed: Google refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        if (grant.RefreshToken is null || !grant.Scopes.Contains(EventsScope))
        {
            logger.LogInformation("Google Calendar sign-in without permission to add events. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        ToolConnection? connection = await connections.FindAsync(workspaceId, connectionId, ct);
        if (connection is null
            || !await connections.TrySaveGrantAsync(workspaceId, connectionId, grant.Email, ["create-events"], protector.Protect(grant.RefreshToken), null, Now, ct))
        {
            return new ToolSignInResponse(connectionId, Expired);
        }

        logger.LogInformation("Google Calendar signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Scopes={Scopes} CanCheckAvailability={CanCheckAvailability}",
            workspaceId, connectionId, string.Join(' ', grant.Scopes), GoogleCalendarScopes.CanCheckAvailability(grant.Scopes));
        return new ToolSignInResponse(connectionId, Allowed);
    }

    // ── Calendly ─────────────────────────────────────────────────────────────

    private async Task<ToolSetupResponse> BeginCalendlyAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        if (!calendlySettings.Value.IsConfigured)
        {
            logger.LogInformation("Tool sign-in not started: it can't be connected on this server. WorkspaceId={WorkspaceId} ToolId={ToolId} Reason={Reason}",
                workspaceId, request.ToolId, calendlySettings.Value.Missing());
            throw new ValidationException(NotAvailable);
        }

        ToolConnection connection = await connections.GetOrAddAsync(workspaceId, ToolCatalog.Calendly, Now, ct);
        if (request.ConnectionId is { } asked && asked != connection.Id)
        {
            throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);
        }

        if (!request.SignInAgain && connection.Status == ToolConnectionStatus.Connected && connection.RefreshTokenEncrypted is not null)
        {
            return ToSetup(connection, null);
        }

        // State encodes the tool so CompleteAsync routes correctly.
        string state = protector.ProtectState(string.Join('|', ToolCatalog.Calendly, connection.Id.ToString("N"), workspaceId, userId ?? string.Empty, string.Empty), SignInLifetime);
        CalendlySettings cs = calendlySettings.Value;
        string url = CalendlyAuthorizeUrl + "?" + string.Join('&', new (string Key, string Value)[]
        {
            ("client_id", cs.ClientId!),
            ("redirect_uri", cs.RedirectUri),
            ("response_type", "code"),
            ("state", state),
        }.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

        logger.LogInformation("Calendly sign-in started. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        return ToSetup(connection, url);
    }

    private async Task<ToolSignInResponse> CompleteCalendlyAsync(string workspaceId, string? userId, SignIn signIn, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (signIn.WorkspaceId != workspaceId || signIn.UserId != (userId ?? string.Empty))
        {
            logger.LogWarning("Calendly sign-in finished by someone other than who started it; refused. WorkspaceId={WorkspaceId} StartedInWorkspaceId={StartedInWorkspaceId}",
                workspaceId, signIn.WorkspaceId);
            return new ToolSignInResponse(Guid.Empty, Refused);
        }

        Guid connectionId = signIn.ConnectionId;
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrEmpty(request.Code))
        {
            logger.LogInformation("Calendly sign-in declined. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Error={Error}", workspaceId, connectionId, request.Error?.Length > 64 ? request.Error[..64] : request.Error);
            return new ToolSignInResponse(connectionId, Refused);
        }

        CalendlyGrant grant;
        try
        {
            grant = await calendlyOAuth.ExchangeCodeAsync(request.Code, calendlySettings.Value.RedirectUri, ct);
        }
        catch (CalendlyOAuthException ex)
        {
            logger.LogWarning(ex, "Calendly sign-in not completed: Calendly refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        // Fetch user and event types so the connect window can show service selection.
        CalendlyUser user;
        IReadOnlyList<CalendlyEventType> eventTypes;
        try
        {
            user = await calendlyApi.GetCurrentUserAsync(grant.AccessToken, ct);
            eventTypes = await calendlyApi.GetEventTypesAsync(grant.AccessToken, user.Uri, ct);
        }
        catch (CalendlyException ex)
        {
            logger.LogWarning(ex, "Calendly sign-in not completed: couldn't read account details. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        // Probe whether this plan supports scheduling links by trying a quick API call. The flag is stored and shown
        // in the UI; at booking time we always try and fall back gracefully regardless.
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

        ToolConnection? connection = await connections.FindAsync(workspaceId, connectionId, ct);
        if (connection is null
            || !await connections.TrySaveGrantAsync(workspaceId, connectionId, user.Email, ["check-availability", "create-bookings"], protector.Protect(grant.RefreshToken), settings.ToJson(), Now, ct))
        {
            return new ToolSignInResponse(connectionId, Expired);
        }

        logger.LogInformation("Calendly signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} EventTypes={EventTypeCount} BooksInChat={BooksInChat}",
            workspaceId, connectionId, eventTypes.Count, booksInChat);
        return new ToolSignInResponse(connectionId, Allowed);
    }

    private async Task<bool> ProbeSchedulingLinksAsync(string accessToken, IReadOnlyList<CalendlyEventType> eventTypes, CancellationToken ct)
    {
        CalendlyEventType? first = eventTypes.FirstOrDefault(et => et.Active && !et.Hidden);
        if (first is null) return false;
        try
        {
            await calendlyApi.CreateSchedulingLinkAsync(accessToken, first.Uri, ct);
            return true;
        }
        catch (CalendlyException ex) when (ex.Failure == CalendlyFailure.PlanNotSupported)
        {
            return false;
        }
        catch (CalendlyException)
        {
            // Network trouble or other error — don't penalise the account; assume capable.
            return true;
        }
    }

    // ── Cal.com ──────────────────────────────────────────────────────────────

    private async Task<ToolSetupResponse> BeginCalComAsync(string workspaceId, string? userId, BeginToolSetupRequest request, CancellationToken ct)
    {
        if (!calComSettings.Value.IsConfigured)
        {
            logger.LogInformation("Tool sign-in not started: it can't be connected on this server. WorkspaceId={WorkspaceId} ToolId={ToolId} Reason={Reason}",
                workspaceId, request.ToolId, calComSettings.Value.Missing());
            throw new ValidationException(NotAvailable);
        }

        ToolConnection connection = await connections.GetOrAddAsync(workspaceId, ToolCatalog.CalCom, Now, ct);
        if (request.ConnectionId is { } asked && asked != connection.Id)
        {
            throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);
        }

        if (!request.SignInAgain && connection.Status == ToolConnectionStatus.Connected && connection.RefreshTokenEncrypted is not null)
        {
            return ToSetup(connection, null);
        }

        // No PKCE: Cal.com refuses a code_verifier from a client that sends its secret (checked against its token
        // endpoint, 14 December 2026). The sealed state still binds the sign-in to this person and workspace.
        string state = protector.ProtectState(string.Join('|', ToolCatalog.CalCom, connection.Id.ToString("N"), workspaceId, userId ?? string.Empty, string.Empty), SignInLifetime);
        CalComSettings cs = calComSettings.Value;
        string url = CalComAuthorizeUrl + "?" + string.Join('&', new (string Key, string Value)[]
        {
            ("client_id", cs.ClientId!),
            ("redirect_uri", cs.RedirectUri),
            ("response_type", "code"),
            ("scope", CalComSettings.Scopes),
            ("state", state),
        }.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));

        logger.LogInformation("Cal.com sign-in started. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connection.Id);
        return ToSetup(connection, url);
    }

    private async Task<ToolSignInResponse> CompleteCalComAsync(string workspaceId, string? userId, SignIn signIn, CompleteToolSignInRequest request, CancellationToken ct)
    {
        if (signIn.WorkspaceId != workspaceId || signIn.UserId != (userId ?? string.Empty))
        {
            logger.LogWarning("Cal.com sign-in finished by someone other than who started it; refused. WorkspaceId={WorkspaceId} StartedInWorkspaceId={StartedInWorkspaceId}",
                workspaceId, signIn.WorkspaceId);
            return new ToolSignInResponse(Guid.Empty, Refused);
        }

        Guid connectionId = signIn.ConnectionId;
        if (!string.IsNullOrEmpty(request.Error) || string.IsNullOrEmpty(request.Code))
        {
            logger.LogInformation("Cal.com sign-in declined. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Error={Error}", workspaceId, connectionId, request.Error?.Length > 64 ? request.Error[..64] : request.Error);
            return new ToolSignInResponse(connectionId, Refused);
        }

        CalComGrant grant;
        try
        {
            grant = await calComOAuth.ExchangeCodeAsync(request.Code, calComSettings.Value.RedirectUri, ct);
        }
        catch (CalComOAuthException ex)
        {
            logger.LogWarning(ex, "Cal.com sign-in not completed: Cal.com refused the code. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            return new ToolSignInResponse(connectionId, Refused);
        }

        // Read the account and its services now, so the connect window can show them to choose from.
        CalComUser user;
        IReadOnlyList<CalComEventType> eventTypes;
        try
        {
            user = await calComApi.GetCurrentUserAsync(grant.AccessToken, ct);
            eventTypes = await calComApi.GetEventTypesAsync(grant.AccessToken, user.Username, ct);
        }
        catch (CalComException ex)
        {
            logger.LogWarning(ex, "Cal.com sign-in not completed: couldn't read account details. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} Failure={Failure} Scopes={Scopes}",
                workspaceId, connectionId, ex.Failure, string.Join(' ', grant.Scopes));
            return new ToolSignInResponse(connectionId, Refused);
        }

        CalComConnectionSettings settings = new()
        {
            Username = user.Username,
            TimeZone = user.TimeZone,
            EventTypes = [.. eventTypes.Select(eventType => new CalComStoredEventType
            {
                Id = eventType.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Slug = eventType.Slug,
                Name = eventType.Name,
                BookingUrl = eventType.BookingUrl,
                DurationMinutes = eventType.DurationMinutes,
                Hidden = eventType.Hidden,
            })],
            Pending = true,
        };

        string accountName = string.IsNullOrWhiteSpace(user.Email) ? user.Username : user.Email;
        ToolConnection? connection = await connections.FindAsync(workspaceId, connectionId, ct);
        if (connection is null
            || !await connections.TrySaveGrantAsync(workspaceId, connectionId, accountName, ["check-availability", "create-bookings"], protector.Protect(grant.RefreshToken), settings.ToJson(), Now, ct))
        {
            return new ToolSignInResponse(connectionId, Expired);
        }

        logger.LogInformation("Cal.com signed in. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} EventTypes={EventTypeCount} Scopes={Scopes}",
            workspaceId, connectionId, eventTypes.Count, string.Join(' ', grant.Scopes));
        return new ToolSignInResponse(connectionId, Allowed);
    }

    // ── Shared helpers ───────────────────────────────────────────────────────

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<ToolConnection> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct) =>
        await connections.FindAsync(workspaceId, connectionId, ct) ?? throw new NotFoundException(WorkspaceToolsService.ConnectionNotFound);

    private ToolSetupResponse ToSetup(ToolConnection connection, string? authorizationUrl)
    {
        bool authorized = connection.RefreshTokenEncrypted is not null;

        if (connection.ToolId == ToolCatalog.Calendly)
        {
            CalendlyConnectionSettings? settings = CalendlyConnectionSettings.TryParse(connection.SettingsJson);
            IReadOnlyList<ToolResourceResponse> resources = settings is not null
                ? [.. settings.EventTypes.Select(et => new ToolResourceResponse(et.Uri, et.Name, false, et.Hidden, et.Paid, $"{et.DurationMinutes} min"))]
                : [];
            bool booksInChat = settings?.BooksInChat ?? false;
            return new ToolSetupResponse(connection.Id, connection.Id, connection.ToolId, authorizationUrl, connection.AccountName, authorized,
                connection.GrantedActions, resources, Now.Add(SignInLifetime), connection.Revision, booksInChat);
        }

        if (connection.ToolId == ToolCatalog.CalCom)
        {
            CalComConnectionSettings? settings = CalComConnectionSettings.TryParse(connection.SettingsJson);
            IReadOnlyList<ToolResourceResponse> resources = settings is not null
                ? [.. settings.EventTypes.Select(eventType => new ToolResourceResponse(eventType.Id, eventType.Name, false, eventType.Hidden, false, $"{eventType.DurationMinutes} min"))]
                : [];
            return new ToolSetupResponse(connection.Id, connection.Id, connection.ToolId, authorizationUrl, connection.AccountName, authorized,
                connection.GrantedActions, resources, Now.Add(SignInLifetime), connection.Revision);
        }

        // Google Calendar: main calendar, no special flags.
        return new ToolSetupResponse(connection.Id, connection.Id, connection.ToolId, authorizationUrl, connection.AccountName, authorized,
            connection.GrantedActions, authorized ? [MainCalendar] : [], Now.Add(SignInLifetime), connection.Revision);
    }

    private bool TryOpenState(string? state, out SignIn signIn)
    {
        signIn = new SignIn(string.Empty, Guid.Empty, string.Empty, string.Empty, string.Empty);
        if (string.IsNullOrEmpty(state)) return false;
        try
        {
            string[] parts = protector.UnprotectState(state).Split('|');
            // Format: toolId|connectionId|workspaceId|userId|verifier (verifier empty for Calendly and Cal.com)
            if (parts.Length != 5 || !Guid.TryParseExact(parts[1], "N", out Guid connectionId)) return false;
            signIn = new SignIn(parts[0], connectionId, parts[2], parts[3], parts[4]);
            return true;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private sealed record SignIn(string ToolId, Guid ConnectionId, string WorkspaceId, string UserId, string Verifier);
}
