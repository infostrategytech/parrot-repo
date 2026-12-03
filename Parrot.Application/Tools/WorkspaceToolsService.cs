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
    IOptions<GoogleCalendarSettings> googleCalendar,
    IOptions<CalendlySettings> calendly,
    IAppLogger<WorkspaceToolsService> logger)
{
    // The same words for a missing row and another workspace's, so ids can't be probed.
    public const string ConnectionNotFound = "Tool connection not found.";
    public const string ConnectionChanged = "This tool changed since you opened it. Close this window and try again.";

    /// <summary>Only the owner reads this (the Tools page), so it can always manage what it reads.</summary>
    public async Task<WorkspaceToolsResponse> GetAsync(string workspaceId, CancellationToken ct)
    {
        IReadOnlyList<ToolConnection> found = await connections.GetByWorkspaceAsync(workspaceId, ct);
        List<string> connectable = [];
        if (googleCalendar.Value.IsConfigured) connectable.Add(ToolCatalog.GoogleCalendar);
        if (calendly.Value.IsConfigured) connectable.Add(ToolCatalog.Calendly);
        return new WorkspaceToolsResponse([.. found.Select(ToResponse)], true, connectable);
    }

    /// <summary>Removes the connection and its token, so Parrot can't use the account any more. Events already made
    /// stay in the provider. Nothing is revoked at the provider.</summary>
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

    internal static ToolConnectionResponse ToResponse(ToolConnection connection)
    {
        bool booksInChat = false;
        string? settingsJson = null;

        if (connection.ToolId == ToolCatalog.Calendly && CalendlyConnectionSettings.TryParse(connection.SettingsJson) is { Pending: false } settings)
        {
            booksInChat = settings.BooksInChat;
            settingsJson = connection.SettingsJson;
        }

        return new ToolConnectionResponse(
            connection.Id,
            connection.ToolId,
            connection.AccountName,
            connection.GrantedActions,
            connection.Status,
            connection.ConnectedAt,
            connection.Revision,
            booksInChat,
            settingsJson);
    }
}
