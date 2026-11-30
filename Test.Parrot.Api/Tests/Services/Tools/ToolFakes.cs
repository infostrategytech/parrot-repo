using System.Security.Cryptography;
using Parrot.Application.Conversations;
using Parrot.Application.Logging;
using Parrot.Application.Teams;
using Parrot.Domain.Enums;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Tools;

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
        string workspaceId, Guid connectionId, string? accountName, IReadOnlyList<string> granted, string refreshTokenEncrypted, DateTime now, CancellationToken ct)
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
            UpdatedAt = now, Revision = row.Revision + 1,
        });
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
    public GoogleGrant Grant { get; set; } = new("refresh-new", ["openid", "email", ToolSetupService.EventsScope], "owner@business.test");

    public bool Refuses { get; set; }

    public bool RevokeFails { get; set; }

    public List<(string Code, string Verifier, string RedirectUri)> Exchanges { get; } = [];

    public List<string> Revoked { get; } = [];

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
            : Task.FromResult(new GoogleAccessToken($"access-{refreshToken}-{Refreshed.Count}", TimeSpan.FromHours(1)));
    }

    public Task RevokeAsync(string token, CancellationToken ct)
    {
        Revoked.Add(token);
        return RevokeFails ? throw new GoogleOAuthException("Google answered 400 invalid_token.") : Task.CompletedTask;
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
    public GoogleCalendarFailure? Fails { get; set; }

    /// <summary>Fails only the first this many calls, with <see cref="Fails"/>.</summary>
    public int? FailFirst { get; set; }

    public int Calls { get; private set; }

    public List<(string AccessToken, GoogleCalendarEvent Event)> Inserted { get; } = [];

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
