using System.Security.Cryptography;
using Parrot.Application.Logging;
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

    public Task RevokeAsync(string token, CancellationToken ct)
    {
        Revoked.Add(token);
        return RevokeFails ? throw new GoogleOAuthException("Google answered 400 invalid_token.") : Task.CompletedTask;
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
