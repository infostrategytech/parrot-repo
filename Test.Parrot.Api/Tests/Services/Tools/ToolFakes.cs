using Parrot.Application.Logging;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Tools;

/// <summary>In memory, with the real repository's rules: every lookup by workspace, every change by revision.</summary>
internal sealed class FakeToolConnectionRepository : IToolConnectionRepository
{
    public List<ToolConnection> Connections { get; } = [];

    public Task<IReadOnlyList<ToolConnection>> GetByWorkspaceAsync(string workspaceId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ToolConnection>>([.. Connections.Where(c => c.WorkspaceId == workspaceId)]);

    public Task<ToolConnection?> FindAsync(string workspaceId, Guid connectionId, CancellationToken ct) =>
        Task.FromResult(Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.Id == connectionId));

    public Task<bool> TryDeleteAsync(string workspaceId, Guid connectionId, int expectedRevision, CancellationToken ct)
    {
        ToolConnection? row = Connections.FirstOrDefault(c => c.WorkspaceId == workspaceId && c.Id == connectionId && c.Revision == expectedRevision);
        return Task.FromResult(row is not null && Connections.Remove(row));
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
