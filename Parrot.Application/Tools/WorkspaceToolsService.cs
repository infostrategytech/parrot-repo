using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// The workspace's tool connections. The workspace is always the caller's session's: a connection from another
/// workspace reads exactly like one that doesn't exist. Tools are used by people for now; agents come later.
/// </summary>
public sealed class WorkspaceToolsService(IToolConnectionRepository connections, IAppLogger<WorkspaceToolsService> logger)
{
    // The same words for a missing row and another workspace's, so ids can't be probed.
    public const string ConnectionNotFound = "Tool connection not found.";

    public const string ConnectionChanged = "This tool changed since you opened it. Close this window and try again.";

    public async Task<WorkspaceToolsResponse> GetAsync(string workspaceId, bool canManage, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> found = await connections.GetByWorkspaceAsync(workspaceId, ct);

        // No tool's sign-in is built yet, so none can be connected from here.
        return new WorkspaceToolsResponse([.. found.Select(ToResponse)], canManage, []);
    }

    public async Task DisconnectAsync(string workspaceId, string? userId, Guid connectionId, int expectedRevision, CancellationToken ct)
    {
        ToolConnection connection = await connections.FindAsync(workspaceId, connectionId, ct)
            ?? throw new NotFoundException(ConnectionNotFound);
        if (!await connections.TryDeleteAsync(workspaceId, connectionId, expectedRevision, ct))
        {
            throw new ConflictException(ConnectionChanged);
        }

        logger.LogInformation(
            "Tool disconnected. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} ToolId={ToolId} UserId={UserId}",
            workspaceId,
            connectionId,
            connection.ToolId,
            userId);
    }

    private static ToolConnectionResponse ToResponse(ToolConnection connection) =>
        new (connection.Id, connection.ToolId, connection.AccountName, connection.GrantedActions, connection.Status, connection.ConnectedAt, connection.Revision);
}
