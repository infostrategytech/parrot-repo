using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// The workspace's tool connections. The workspace is always the caller's session's: a connection from another
/// workspace reads exactly like one that doesn't exist. Tools are used by people for now; agents come later.
/// </summary>
public sealed class WorkspaceToolsService(
    IToolConnectionRepository connections,
    IToolCredentialProtector protector,
    IGoogleOAuthClient google,
    IOptions<GoogleCalendarSettings> googleCalendar,
    IAppLogger<WorkspaceToolsService> logger)
{
    // The same words for a missing row and another workspace's, so ids can't be probed.
    public const string ConnectionNotFound = "Tool connection not found.";

    public const string ConnectionChanged = "This tool changed since you opened it. Close this window and try again.";

    public async Task<WorkspaceToolsResponse> GetAsync(string workspaceId, bool canManage, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> found = await connections.GetByWorkspaceAsync(workspaceId, ct);
        return new WorkspaceToolsResponse(
            [.. found.Select(ToResponse)],
            canManage,
            googleCalendar.Value.IsConfigured ? [ToolCatalog.GoogleCalendar] : []);
    }

    /// <summary>Removes the connection, then ends Parrot's access at the provider. Events already made stay there.</summary>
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

        if (connection.RefreshTokenEncrypted is { } encrypted)
        {
            // Best effort: the row is gone, so Parrot can't use the token either way. Google drops it when revoked,
            // or the person can remove yára from their Google account.
            try
            {
                await google.RevokeAsync(protector.Unprotect(encrypted), ct);
            }
            catch (Exception ex) when (ex is GoogleOAuthException or CryptographicException)
            {
                logger.LogWarning(ex, "Google token not revoked on disconnect. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId}", workspaceId, connectionId);
            }
        }
    }

    internal static ToolConnectionResponse ToResponse(ToolConnection connection) =>
        new (connection.Id, connection.ToolId, connection.AccountName, connection.GrantedActions, connection.Status, connection.ConnectedAt, connection.Revision);
}
