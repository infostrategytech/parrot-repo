using System.Security.Cryptography;
using System.Text.Json;
using Parrot.Application.Agents;
using Parrot.Application.Conversations;
using Parrot.Application.Logging;
using Parrot.Application.Teams;
using Parrot.Domain.Enums;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tools;

/// <summary>In memory, keyed by workspace and agent like the real table: one booking tool per agent.</summary>
internal sealed class FakeAgentBookingToolRepository : IAgentBookingToolRepository
{
    public Dictionary<(string WorkspaceId, string AgentId), string> Tools { get; } = [];

    public Task<string?> FindAsync(string workspaceId, string agentId, CancellationToken ct) =>
        Task.FromResult(Tools.TryGetValue((workspaceId, agentId), out string? toolId) ? toolId : null);

    public Task<IReadOnlyList<AgentBookingTool>> ListAsync(string workspaceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<AgentBookingTool>>([.. Tools
            .Where(entry => entry.Key.WorkspaceId == workspaceId)
            .Select(entry => new AgentBookingTool { WorkspaceId = workspaceId, AgentId = entry.Key.AgentId, ToolId = entry.Value })]);

    public Task SetAsync(string workspaceId, string agentId, string toolId, DateTime now, CancellationToken ct)
    {
        Tools[(workspaceId, agentId)] = toolId;
        return Task.CompletedTask;
    }

    public Task<bool> TryDeleteAsync(string workspaceId, string agentId, string toolId, CancellationToken ct) =>
        Task.FromResult(Tools.TryGetValue((workspaceId, agentId), out string? held) && held == toolId && Tools.Remove((workspaceId, agentId)));
}

/// <summary>In memory, with the real repository's rules: every lookup by workspace, every guarded change by revision.</summary>
internal sealed class FakeToolConnectionRepository : IToolConnectionRepository
{
    public List<ToolConnection> Connections { get; } = [];

    public Task<IReadOnlyList<ToolConnection>> GetByWorkspaceAsync(string workspaceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolConnection>>([.. Connections.Where(c => c.WorkspaceId == workspaceId)]);

    public Task<ToolConnection?> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct) =>
        Task.FromResult(Find(workspaceId, connectionId));

    public Task<ToolConnection> GetOrAddAsync(string workspaceId, string toolId, DateTime now, CancellationToken ct)
    {
        ToolConnection? found = Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.ToolId == toolId);
        if (found is null)
        {
            found = new ToolConnection { WorkspaceId = workspaceId, ToolId = toolId, Status = ToolConnectionStatus.SetupIncomplete, CreatedAt = now, UpdatedAt = now };
            Connections.Add(found);
        }

        return Task.FromResult(found);
    }

    public Task<bool> TrySaveGrantAsync(
        string workspaceId, Guid connectionId, string? accountName, IReadOnlyList<string> granted, string refreshTokenEncrypted, string? settingsJson, DateTime now, CancellationToken ct)
    {
        ToolConnection? row = Find(workspaceId, connectionId);
        if (row is null)
        {
            return Task.FromResult(false);
        }

        // A new row, as the database hands back a fresh copy: what callers read earlier stays as it was.
        Replace(row, new ToolConnection
        {
            Id = row.Id, WorkspaceId = row.WorkspaceId, ToolId = row.ToolId, Status = row.Status, ConnectedAt = row.ConnectedAt, ConnectedBy = row.ConnectedBy,
            CreatedAt = row.CreatedAt, AccountName = accountName, GrantedActions = [.. granted], RefreshTokenEncrypted = refreshTokenEncrypted,
            SettingsJson = settingsJson, UpdatedAt = now, Revision = row.Revision + 1,
        });
        return Task.FromResult(true);
    }

    public Task<bool> TrySaveSettingsAsync(string workspaceId, Guid connectionId, string? settingsJson, int expectedRevision, DateTime now, CancellationToken ct)
    {
        ToolConnection? row = Find(workspaceId, connectionId);
        if (row is null || row.Revision != expectedRevision)
        {
            return Task.FromResult(false);
        }

        row.SettingsJson = settingsJson;
        row.UpdatedAt = now;
        row.Revision = expectedRevision + 1;
        return Task.FromResult(true);
    }

    public Task<bool> TryConnectAsync(string workspaceId, Guid connectionId, int expectedRevision, string? userId, DateTime now, CancellationToken ct)
    {
        ToolConnection? row = Find(workspaceId, connectionId);
        if (row is null || row.Revision != expectedRevision || row.RefreshTokenEncrypted is null)
        {
            return Task.FromResult(false);
        }

        row.Status = ToolConnectionStatus.Connected;
        row.ConnectedAt = now;
        row.ConnectedBy = userId;
        row.Revision = expectedRevision + 1;
        return Task.FromResult(true);
    }

    public Task<bool> TryReplaceRefreshTokenAsync(string workspaceId, Guid connectionId, string expectedEncrypted, string refreshTokenEncrypted, DateTime now, CancellationToken ct)
    {
        ToolConnection? found = Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.RefreshTokenEncrypted == expectedEncrypted);
        if (found is null)
        {
            return Task.FromResult(false);
        }

        found.RefreshTokenEncrypted = refreshTokenEncrypted;
        found.UpdatedAt = now;
        return Task.FromResult(true);
    }

    public Task<bool> TryMarkNeedsAttentionAsync(string workspaceId, Guid connectionId, DateTime now, CancellationToken ct)
    {
        ToolConnection? row = Find(workspaceId, connectionId);
        if (row is null || row.Status != ToolConnectionStatus.Connected)
        {
            return Task.FromResult(false);
        }

        row.Status = ToolConnectionStatus.NeedsAttention;
        row.Revision++;
        return Task.FromResult(true);
    }

    public Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct)
    {
        ToolConnection? row = Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision);
        return Task.FromResult(row is not null && Connections.Remove(row));
    }

    private ToolConnection? Find(string workspaceId, Guid connectionId) =>
        Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.Id == connectionId);

    private void Replace(ToolConnection row, ToolConnection with) => Connections[Connections.IndexOf(row)] = with;
}

/// <summary>Readable on purpose, so tests can see what was sealed and stored. An expired or altered state throws as the real one does.</summary>
internal sealed class FakeToolCredentialProtector : IToolCredentialProtector
{
    public bool StatesExpired { get; set; }

    public TimeSpan? LastLifetime { get; private set; }

    public string Protect(string value) => "enc:" + value;

    public string Unprotect(string protectedValue) =>
        protectedValue.StartsWith("enc:", StringComparison.Ordinal) ? protectedValue[4..] : throw new CryptographicException("Not ours.");

    public string ProtectState(string value, TimeSpan lifetime)
    {
        LastLifetime = lifetime;
        return "sealed:" + value;
    }

    public string UnprotectState(string protectedState) =>
        !StatesExpired && protectedState.StartsWith("sealed:", StringComparison.Ordinal) ? protectedState[7..] : throw new CryptographicException("Altered or expired.");
}

internal sealed class FakeGoogleOAuthClient : IGoogleOAuthClient
{
    public GoogleGrant Grant { get; set; } = new("refresh-new", ["openid", "email", GoogleCalendarConnector.EventsScope], "owner@business.test");

    public bool Refuses { get; set; }

    public List<(string Code, string Verifier, string RedirectUri)> Exchanges { get; } = [];

    public Task<GoogleGrant> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct)
    {
        Exchanges.Add((code, codeVerifier, redirectUri));
        return Refuses ? throw new GoogleOAuthException("Google answered 400 invalid_grant.") : Task.FromResult(Grant);
    }

    /// <summary>What refreshing does: null hands out an access token; otherwise this is thrown.</summary>
    public Exception? RefreshFails { get; set; }

    public List<string> Refreshed { get; } = [];

    public Task<GoogleAccessToken> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        Refreshed.Add(refreshToken);
        return RefreshFails is { } failure
            ? Task.FromException<GoogleAccessToken>(failure)
            : Task.FromResult(new GoogleAccessToken($"access-{refreshToken}-{Refreshed.Count}", TimeSpan.FromHours(1), ["https://www.googleapis.com/auth/calendar.events"]));
    }
}

/// <summary>Hands out "access-{refresh token}-{n}", a new n after Forget, as the real cache refreshes after being told to forget.</summary>
internal sealed class FakeGoogleAccessTokens(IToolCredentialProtector protector) : IGoogleAccessTokens
{
    private int _generation = 1;

    public Exception? Fails { get; set; }

    public int Asked { get; private set; }

    public int Forgotten { get; private set; }

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct)
    {
        Asked++;
        return Fails is { } failure
            ? Task.FromException<string>(failure)
            : Task.FromResult($"access-{protector.Unprotect(connection.RefreshTokenEncrypted!)}-{_generation}");
    }

    public void Forget(ToolConnection connection)
    {
        Forgotten++;
        _generation++;
    }
}

internal sealed class FakeGoogleCalendarClient : IGoogleCalendarClient
{
    /// <summary>Failure applied to InsertEventAsync, DeleteEventAsync, and UpdateEventTimesAsync.</summary>
    public GoogleCalendarFailure? Fails { get; set; }

    /// <summary>Fails only the first this many calls (Insert/Delete/Update), with <see cref="Fails"/>.</summary>
    public int? FailFirst { get; set; }

    /// <summary>Failure applied only to ListBusyPeriodsAsync (independent of <see cref="Fails"/>).</summary>
    public GoogleCalendarFailure? BusyFails { get; set; }

    /// <summary>Periods returned by ListBusyPeriodsAsync when it doesn't fail.</summary>
    public List<(DateTime StartsAt, DateTime EndsAt)> BusyPeriods { get; } = [];

    public int Calls { get; private set; }
    public int BusyCalls { get; private set; }

    public List<(string AccessToken, GoogleCalendarEvent Event)> Inserted { get; } = [];
    public List<(string AccessToken, string EventId)> Deleted { get; } = [];
    public List<(string AccessToken, string EventId, DateTime Start, DateTime End, string TimeZone)> Updated { get; } = [];

    public Task<string?> InsertEventAsync(string accessToken, GoogleCalendarEvent calendarEvent, CancellationToken ct)
    {
        Calls++;
        if (Fails is { } failure && (FailFirst is null || Calls <= FailFirst))
        {
            return Task.FromException<string?>(new GoogleCalendarException(failure, $"Google Calendar refused: {failure}."));
        }

        Inserted.Add((accessToken, calendarEvent));
        return Task.FromResult<string?>($"https://www.google.com/calendar/event?eid={calendarEvent.Id}");
    }

    public Task DeleteEventAsync(string accessToken, string eventId, CancellationToken ct)
    {
        Calls++;
        if (Fails is { } failure && (FailFirst is null || Calls <= FailFirst))
        {
            return Task.FromException(new GoogleCalendarException(failure, $"Google Calendar refused: {failure}."));
        }

        Deleted.Add((accessToken, eventId));
        return Task.CompletedTask;
    }

    public Task UpdateEventTimesAsync(string accessToken, string eventId, DateTime start, DateTime end, string timeZone, CancellationToken ct)
    {
        Calls++;
        if (Fails is { } failure && (FailFirst is null || Calls <= FailFirst))
        {
            return Task.FromException(new GoogleCalendarException(failure, $"Google Calendar refused: {failure}."));
        }

        Updated.Add((accessToken, eventId, start, end, timeZone));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<(DateTime StartsAt, DateTime EndsAt)>> ListBusyPeriodsAsync(string accessToken, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        BusyCalls++;
        if (BusyFails is { } failure)
        {
            return Task.FromException<IReadOnlyList<(DateTime, DateTime)>>(new GoogleCalendarException(failure, $"Google Calendar refused: {failure}."));
        }

        IReadOnlyList<(DateTime, DateTime)> overlapping = [.. BusyPeriods.Where(p => p.StartsAt < toUtc && p.EndsAt > fromUtc)];
        return Task.FromResult(overlapping);
    }
}

internal sealed class FakeCalendlyOAuthClient : ICalendlyOAuthClient
{
    public CalendlyGrant Grant { get; set; } = new("access-new", "refresh-new", TimeSpan.FromHours(2));

    public bool Refuses { get; set; }

    public List<string> Exchanges { get; } = [];

    public Task<CalendlyGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        Exchanges.Add(code);
        return Refuses ? throw new CalendlyOAuthException("Calendly answered 400.") : Task.FromResult(Grant);
    }

    public Exception? RefreshFails { get; set; }

    public Task<CalendlyAccessToken> RefreshAsync(string refreshToken, CancellationToken ct) =>
        RefreshFails is { } failure
            ? Task.FromException<CalendlyAccessToken>(failure)
            : Task.FromResult(new CalendlyAccessToken($"access-{refreshToken}", TimeSpan.FromHours(2)));
}

internal sealed class FakeCalendlyClient : ICalendlyClient
{
    public CalendlyUser User { get; set; } = new("https://api.calendly.com/users/abc", "owner@business.test", "https://api.calendly.com/organizations/org1");

    public List<CalendlyEventType> EventTypes { get; set; } =
    [
        new("https://api.calendly.com/event_types/et1", "30 Minute Meeting", "https://calendly.com/owner/30min", 30, true, false, false),
        new("https://api.calendly.com/event_types/et2", "60 Minute Meeting", "https://calendly.com/owner/60min", 60, true, false, false),
    ];

    public bool SchedulingLinkSupported { get; set; } = true;

    /// <summary>When set, CreateSchedulingLinkAsync throws TokenRejected for this event type URI.</summary>
    public string? TokenRejectedFor { get; set; }

    public List<string> LinksCreated { get; } = [];

    public Task<CalendlyUser> GetCurrentUserAsync(string accessToken, CancellationToken ct) => Task.FromResult(User);

    public Task<IReadOnlyList<CalendlyEventType>> GetEventTypesAsync(string accessToken, string userUri, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CalendlyEventType>>(EventTypes);

    public Task<CalendlySchedulingLink> CreateSchedulingLinkAsync(string accessToken, string eventTypeUri, CancellationToken ct)
    {
        if (TokenRejectedFor == eventTypeUri)
        {
            return Task.FromException<CalendlySchedulingLink>(new CalendlyException(CalendlyFailure.TokenRejected, "Token rejected."));
        }

        if (!SchedulingLinkSupported)
        {
            return Task.FromException<CalendlySchedulingLink>(new CalendlyException(CalendlyFailure.PlanNotSupported, "Upgrade required."));
        }

        LinksCreated.Add(eventTypeUri);
        return Task.FromResult(new CalendlySchedulingLink($"https://calendly.com/d/link/{LinksCreated.Count}"));
    }
}

internal sealed class FakeCalendlyAccessTokens : ICalendlyAccessTokens
{
    public Exception? Fails { get; set; }

    public int Asked { get; private set; }

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct)
    {
        Asked++;
        return Fails is { } failure
            ? Task.FromException<string>(failure)
            : Task.FromResult($"calendly-access-{connection.Id:N}");
    }

    public void Forget(ToolConnection connection) { }
}

internal sealed class FakeCalendarEventRepository : ICalendarEventRepository
{
    public List<CalendarEvent> Events { get; } = [];

    public Task<CalendarEvent?> FindAsync(string workspaceId, Guid id, CancellationToken ct) =>
        Task.FromResult(Events.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.Id == id));

    public Task<bool> TryAddAsync(CalendarEvent calendarEvent, CancellationToken ct)
    {
        if (Events.Any(e => e.WorkspaceId == calendarEvent.WorkspaceId && e.Id == calendarEvent.Id))
        {
            return Task.FromResult(false);
        }

        Events.Add(calendarEvent);
        return Task.FromResult(true);
    }

    public Task<bool> TryCancelAsync(string workspaceId, Guid id, DateTime cancelledAt, CancellationToken ct)
    {
        CalendarEvent? ev = Events.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null);
        if (ev is null)
        {
            return Task.FromResult(false);
        }

        ev.CancelledAt = cancelledAt;
        return Task.FromResult(true);
    }

    public Task<bool> TrySetProductAsync(string workspaceId, Guid id, Guid productId, CancellationToken ct)
    {
        CalendarEvent? ev = Events.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.Id == id);
        if (ev is not null) ev.ProductId = productId;
        return Task.FromResult(ev is not null);
    }

    public Task<bool> TryUpdateTimesAsync(string workspaceId, Guid id, DateTime startsAt, DateTime endsAt, string timeZone, CancellationToken ct)
    {
        CalendarEvent? ev = Events.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null);
        if (ev is null)
        {
            return Task.FromResult(false);
        }

        ev.StartsAt = startsAt;
        ev.EndsAt = endsAt;
        ev.TimeZone = timeZone;
        return Task.FromResult(true);
    }

    public Task<bool> TrySetBookingAsync(string workspaceId, Guid id, string externalId, DateTime startsAt, DateTime endsAt, string? link, CancellationToken ct)
    {
        CalendarEvent? ev = Events.FirstOrDefault(e => e.WorkspaceId == workspaceId && e.Id == id && e.CancelledAt == null);
        if (ev is null)
        {
            return Task.FromResult(false);
        }

        (ev.ExternalId, ev.StartsAt, ev.EndsAt, ev.Link) = (externalId, startsAt, endsAt, link);
        return Task.FromResult(true);
    }

    public Task<bool> TryDeleteUnbookedAsync(string workspaceId, Guid id, CancellationToken ct) =>
        Task.FromResult(Events.RemoveAll(e => e.WorkspaceId == workspaceId && e.Id == id && e.ExternalId == null && e.ToolId == ToolCatalog.CalCom) > 0);

    public Task<bool> HasOverlapAsync(string workspaceId, DateTime startsAt, DateTime endsAt, Guid? excludeId, CancellationToken ct)
    {
        bool found = Events.Any(e =>
            e.WorkspaceId == workspaceId
            && (e.ToolId == null || e.ToolId == ToolCatalog.GoogleCalendar)
            && e.CancelledAt == null
            && (excludeId == null || e.Id != excludeId)
            && e.StartsAt < endsAt
            && e.EndsAt > startsAt);
        return Task.FromResult(found);
    }
}

/// <summary>Each workspace's channel connections.</summary>
internal sealed class FakeConnectionDirectory : IWorkspaceConnectionDirectory
{
    public Dictionary<string, List<Guid>> Channels { get; } = [];

    public Task<IReadOnlyList<(Guid Id, MessagingPlatform Platform)>> ListAsync(string workspaceId) =>
        Task.FromResult<IReadOnlyList<(Guid Id, MessagingPlatform Platform)>>(
            [.. Channels.GetValueOrDefault(workspaceId, []).Select(id => (id, MessagingPlatform.WhatsApp))]);

    public Task<string?> ChatLinkAsync(string workspaceId, Guid connectionId, CancellationToken ct = default) => Task.FromResult<string?>(null);
}

internal sealed class FakeNoteStore : IConversationNoteStore
{
    public bool Fails { get; set; }

    public List<(string Owner, Guid Connection, string Sender, string Text, string AuthorName)> Added { get; } = [];

    public Task<IReadOnlyList<ConversationNote>> ListAsync(string owner, Guid connection, string sender, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ConversationNote>>([]);

    public Task<ConversationNote> AddAsync(string owner, Guid connection, string sender, string text, string authorId, string authorName, CancellationToken ct)
    {
        if (Fails)
        {
            return Task.FromException<ConversationNote>(new InvalidOperationException("Mongo is down."));
        }

        Added.Add((owner, connection, sender, text, authorName));
        return Task.FromResult(new ConversationNote("note-1", text, authorId, authorName, DateTime.UtcNow));
    }

    public Task<bool> DeleteAsync(string owner, Guid connection, string sender, string noteId, CancellationToken ct) => Task.FromResult(false);
}

internal sealed class FakeAgentOrchestratorClient : IAgentOrchestratorClient
{
    public Task<ApprovalDecisionResult> DecideApprovalAsync(string ownerUserId, string approvalId, ApprovalDecision decision, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ApprovalDecisionResult(null, null, null));

    public Task<JsonElement> GetTraceAsync(string ownerUserId, string traceId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{}").RootElement);

    public Task<JsonElement> GetRegistryAsync(string ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult(JsonDocument.Parse("{}").RootElement);

    public Task<TestTurnResult> RunTestTurnAsync(string ownerUserId, TestTurnRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TestTurnResult(null, null, null, null, 0));

    public Task<IReadOnlyDictionary<string, ConversationAgentRef>> GetChannelAgentMapAsync(string ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<string, ConversationAgentRef>>(new Dictionary<string, ConversationAgentRef>());

    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<ConversationAgentRef>>> GetConnectionAgentsAsync(string ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<ConversationAgentRef>>>(new Dictionary<Guid, IReadOnlyList<ConversationAgentRef>>());

    public Task<IReadOnlyList<ConversationAgentRef>> ListAgentsAsync(string ownerUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ConversationAgentRef>>([]);

    /// <summary>Each agent's specialists (tool ids), in the order they were connected.</summary>
    public Dictionary<string, List<string>> Specialists { get; } = [];

    /// <summary>Every disconnect, in order: (agent, tool id).</summary>
    public List<(string AgentId, string ToolId)> Disconnected { get; } = [];

    /// <summary>When set, listing specialists fails as if the orchestrator were down.</summary>
    public bool Unavailable { get; set; }

    /// <summary>The id each specialist call was made as, in order: the AI service keys agents on it.</summary>
    public List<string> CalledAs { get; } = [];

    public Task<IReadOnlyList<string>> ListAgentSpecialistsAsync(string ownerUserId, string agentId, CancellationToken cancellationToken = default)
    {
        CalledAs.Add(ownerUserId);
        return Unavailable
            ? Task.FromException<IReadOnlyList<string>>(new ServiceUnavailableException("The orchestrator is unavailable.", new HttpRequestException("down")))
            : Task.FromResult<IReadOnlyList<string>>(Specialists.TryGetValue(agentId, out List<string>? list) ? [.. list] : []);
    }

    public Task ConnectSpecialistAsync(string ownerUserId, string agentId, string specialistId, CancellationToken cancellationToken = default)
    {
        CalledAs.Add(ownerUserId);
        List<string> list = Specialists.TryGetValue(agentId, out List<string>? found) ? found : Specialists[agentId] = [];
        if (!list.Contains(specialistId)) list.Add(specialistId);
        return Task.CompletedTask;
    }

    public Task DisconnectSpecialistAsync(string ownerUserId, string agentId, string specialistId, CancellationToken cancellationToken = default)
    {
        CalledAs.Add(ownerUserId);
        Disconnected.Add((agentId, specialistId));
        if (Specialists.TryGetValue(agentId, out List<string>? list)) list.Remove(specialistId);
        return Task.CompletedTask;
    }
}

internal sealed class FakeCalComOAuthClient : ICalComOAuthClient
{
    public CalComGrant Grant { get; set; } = new("access-new", "refresh-new", TimeSpan.FromMinutes(30), [.. CalComSettings.Scopes.Split(' ')]);

    public bool Refuses { get; set; }

    public List<(string Code, string RedirectUri)> Exchanges { get; } = [];

    public Task<CalComGrant> ExchangeCodeAsync(string code, string redirectUri, CancellationToken ct)
    {
        Exchanges.Add((code, redirectUri));
        return Refuses ? Task.FromException<CalComGrant>(new CalComOAuthException("Cal.com answered 400 invalid_grant.")) : Task.FromResult(Grant);
    }

    /// <summary>Refresh tokens Cal.com has spent: refreshing with one again is refused as revoked, as Cal.com does.</summary>
    public HashSet<string> Spent { get; } = [];

    public List<string> Refreshed { get; } = [];

    /// <summary>Thrown by the next refresh, if set.</summary>
    public Exception? RefreshFails { get; set; }

    /// <summary>Hands out "access-{n}" and rotates the refresh token to "refresh-{n}".</summary>
    public Task<CalComGrant> RefreshAsync(string refreshToken, CancellationToken ct)
    {
        Refreshed.Add(refreshToken);
        if (RefreshFails is { } failure)
        {
            RefreshFails = null;
            return Task.FromException<CalComGrant>(failure);
        }

        if (!Spent.Add(refreshToken))
        {
            return Task.FromException<CalComGrant>(new CalComAccessRevokedException("Cal.com answered 400 invalid_grant."));
        }

        int n = Refreshed.Count;
        return Task.FromResult(new CalComGrant($"access-{n}", $"refresh-{n + 1}", TimeSpan.FromMinutes(30), []));
    }
}

internal sealed class FakeCalComClient : ICalComClient
{
    public CalComUser User { get; set; } = new("ada-shop", "owner@business.test", "Africa/Lagos");

    public List<CalComEventType> EventTypes { get; set; } =
    [
        new(101, "consultation", "Consultation", 30, "https://cal.com/ada-shop/consultation", false),
        new(102, "fitting", "Fitting", 60, "https://cal.com/ada-shop/fitting", true),
    ];

    public CalComFailure? Fails { get; set; }

    public List<(string AccessToken, string Username)> EventTypeReads { get; } = [];

    public Task<CalComUser> GetCurrentUserAsync(string accessToken, CancellationToken ct) =>
        Fails is { } failure ? Task.FromException<CalComUser>(new CalComException(failure, "Cal.com answered 403.")) : Task.FromResult(User);

    public Task<IReadOnlyList<CalComEventType>> GetEventTypesAsync(string accessToken, string username, CancellationToken ct)
    {
        EventTypeReads.Add((accessToken, username));
        return Task.FromResult<IReadOnlyList<CalComEventType>>(EventTypes);
    }

    /// <summary>The bookings Cal.com holds, by uid, with the request id put in each one's metadata.</summary>
    public Dictionary<string, (CalComBooking Booking, Guid RequestId, long EventTypeId)> Bookings { get; } = [];

    /// <summary>Thrown by the next booking calls, one per call, in order; then they work.</summary>
    public Queue<CalComFailure> BookingFails { get; } = new();

    /// <summary>When set, a booking is made at Cal.com but its answer is "lost" with this failure.</summary>
    public CalComFailure? LosesAnswer { get; set; }

    public List<DateTime> FreeStarts { get; } = [];

    public List<string> Calls { get; } = [];

    public List<string> TokensUsed { get; } = [];

    public List<CalComNewBooking> Created { get; } = [];

    public List<(string Uid, string? RescheduledBy)> Rescheduled { get; } = [];

    private int _uids;

    public Task<IReadOnlyList<DateTime>> GetAvailableStartsAsync(string accessToken, long eventTypeId, DateTime fromUtc, DateTime toUtc, CancellationToken ct) =>
        Run("slots", accessToken, () => (IReadOnlyList<DateTime>)[.. FreeStarts.Where(start => start >= fromUtc && start < toUtc)]);

    public Task<CalComBooking> CreateBookingAsync(string accessToken, CalComNewBooking booking, CancellationToken ct) =>
        Run("create", accessToken, () =>
        {
            Created.Add(booking);
            CalComBooking made = Add(booking.StartUtc, booking.RequestId, booking.EventTypeId);
            if (LosesAnswer is { } lost)
            {
                LosesAnswer = null;
                throw new CalComException(lost, "Cal.com answered 502.");
            }

            return made;
        });

    public Task<CalComBooking?> FindBookingAsync(string accessToken, long eventTypeId, DateTime startUtc, Guid requestId, CancellationToken ct) =>
        Run("find", accessToken, () => Bookings.Values.Where(b => b.RequestId == requestId && b.EventTypeId == eventTypeId).Select(b => (CalComBooking?)b.Booking).FirstOrDefault());

    public Task<CalComBooking?> GetBookingAsync(string accessToken, string uid, CancellationToken ct) =>
        Run("get", accessToken, () => Bookings.TryGetValue(uid, out (CalComBooking Booking, Guid RequestId, long EventTypeId) found) ? found.Booking : null);

    public Task CancelBookingAsync(string accessToken, string uid, CancellationToken ct) =>
        Run("cancel", accessToken, () =>
        {
            if (!Bookings.TryGetValue(uid, out (CalComBooking Booking, Guid RequestId, long EventTypeId) found) || found.Booking.Status == "cancelled")
            {
                throw new CalComException(CalComFailure.Failed, "Cal.com answered 400.");
            }

            Bookings[uid] = found with { Booking = found.Booking with { Status = "cancelled" } };
            return true;
        });

    public Task<CalComBooking> RescheduleBookingAsync(string accessToken, string uid, DateTime startUtc, string? rescheduledBy, CancellationToken ct) =>
        Run("reschedule", accessToken, () =>
        {
            (CalComBooking Booking, Guid RequestId, long EventTypeId) old = Bookings[uid];
            Rescheduled.Add((uid, rescheduledBy));
            Bookings[uid] = old with { Booking = old.Booking with { Status = "cancelled" } };
            return Add(startUtc, old.RequestId, old.EventTypeId);
        });

    private CalComBooking Add(DateTime startUtc, Guid requestId, long eventTypeId)
    {
        int minutes = EventTypes.FirstOrDefault(e => e.Id == eventTypeId)?.DurationMinutes ?? 30;
        CalComBooking made = new($"uid-{++_uids}", startUtc, startUtc.AddMinutes(minutes), "accepted");
        Bookings[made.Uid] = (made, requestId, eventTypeId);
        return made;
    }

    private Task<T> Run<T>(string call, string accessToken, Func<T> work)
    {
        Calls.Add(call);
        TokensUsed.Add(accessToken);
        try
        {
            return BookingFails.TryDequeue(out CalComFailure failure)
                ? Task.FromException<T>(new CalComException(failure, "Cal.com answered with a failure."))
                : Task.FromResult(work());
        }
        catch (CalComException ex)
        {
            return Task.FromException<T>(ex);
        }
    }
}

/// <summary>Hands out "calcom-access-{n}", a new n after Forget.</summary>
internal sealed class FakeCalComAccessTokens : ICalComAccessTokens
{
    private int _generation = 1;

    public Exception? Fails { get; set; }

    public int Forgotten { get; private set; }

    public Task<string> GetAsync(ToolConnection connection, CancellationToken ct) =>
        Fails is { } failure ? Task.FromException<string>(failure) : Task.FromResult($"calcom-access-{_generation}");

    public void Forget(ToolConnection connection)
    {
        Forgotten++;
        _generation++;
    }
}

internal sealed class NullAppLogger<T> : IAppLogger<T>
{
    public void LogDebug(string message, params object?[] args) { }

    public void LogInformation(string message, params object?[] args) { }

    public void LogWarning(string message, params object?[] args) { }

    public void LogWarning(Exception exception, string message, params object?[] args) { }

    public void LogError(string message, params object?[] args) { }

    public void LogError(Exception exception, string message, params object?[] args) { }

    public IDisposable BeginEntityScope(string entityType, string entityId) => new Scope();

    private sealed class Scope : IDisposable
    {
        public void Dispose() { }
    }
}

internal static class ToolConnectors
{
    /// <summary>The three tools' connectors over fakes, as the API registers them.</summary>
    public static IToolConnector[] For(
        GoogleCalendarSettings google, CalendlySettings calendly, CalComSettings calCom,
        FakeGoogleOAuthClient? googleOAuth = null, FakeCalendlyOAuthClient? calendlyOAuth = null, FakeCalendlyClient? calendlyApi = null,
        FakeCalComOAuthClient? calComOAuth = null, FakeCalComClient? calComApi = null) =>
    [
        new GoogleCalendarConnector(googleOAuth ?? new(), Microsoft.Extensions.Options.Options.Create(google), new NullAppLogger<GoogleCalendarConnector>()),
        new CalendlyConnector(calendlyOAuth ?? new(), calendlyApi ?? new(), Microsoft.Extensions.Options.Options.Create(calendly), new NullAppLogger<CalendlyConnector>()),
        new CalComConnector(calComOAuth ?? new(), calComApi ?? new(), Microsoft.Extensions.Options.Options.Create(calCom), new NullAppLogger<CalComConnector>()),
    ];
}
