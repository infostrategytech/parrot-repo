using Parrot.Application.Agents;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Logging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Tools;

/// <summary>
/// The workspace's tool connections. The workspace is always the caller's session's: a connection from another
/// workspace reads exactly like one that doesn't exist.
/// </summary>
public sealed class WorkspaceToolsService(
    IToolConnectionRepository connections,
    IAgentOrchestratorClient orchestrator,
    IEnumerable<IToolConnector> connectors,
    IAppLogger<WorkspaceToolsService> logger,
    Parrot.Application.Audit.IAuditTrail? audit = null)
{
    // The same words for a missing row and another workspace's, so ids can't be probed.
    public const string ConnectionNotFound = "Tool connection not found.";
    public const string ConnectionChanged = "This tool changed since you opened it. Close this window and try again.";

    /// <summary>Only the owner reads this (the Tools page), so it can always manage what it reads.
    /// Pass agentId to also include that agent's specialist connections.</summary>
    public async Task<WorkspaceToolsResponse> GetAsync(string workspaceId, CancellationToken ct, string? agentId = null)
    {
        IReadOnlyList<ToolConnection> found = await connections.GetByWorkspaceAsync(workspaceId, ct);
        List<string> connectable = [.. connectors.Where(connector => connector.Missing() is null).Select(connector => connector.ToolId)];

        IReadOnlyList<AgentAccessResponse>? agentAccess = null;
        if (agentId is not null)
        {
            try
            {
                IReadOnlyList<string> specialists = await orchestrator.ListAgentSpecialistsAsync(workspaceId, agentId, ct);
                agentAccess = [.. specialists.SelectMany(specialistId => ToolsFor(specialistId, found))
                    .Where(c => c.Status == ToolConnectionStatus.Connected)
                    .Select(c => new AgentAccessResponse(agentId, c.Id, c.GrantedActions,
                        IsScheduling(c.ToolId) ? "AskFirst" : "Automatic"))];
            }
            catch (Parrot.Domain.Exceptions.ServiceUnavailableException ex)
            {
                logger.LogWarning(ex,
                    "agent.specialists.unavailable AgentId={AgentId} — returning empty access; OmniAi may not be enabled",
                    agentId);
            }
        }

        return new WorkspaceToolsResponse([.. found.Select(ToResponse)], true, connectable, agentAccess);
    }

    private static bool IsScheduling(string toolId) => ToolCatalog.Find(toolId)?.Kind == ToolKind.Bookings;

    // The workspace's connections a specialist stands for. Bookings says only that the agent has a booking tool, so it
    // is the workspace's one booking tool; with several, which one isn't known here (the agent books through none).
    private static IEnumerable<ToolConnection> ToolsFor(string specialistId, IReadOnlyList<ToolConnection> found)
    {
        if (specialistId != ToolCatalog.BookingsSpecialist)
            return found.Where(c => c.ToolId == specialistId);

        List<ToolConnection> booking = [.. found.Where(c => IsScheduling(c.ToolId)
            && c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention)];
        return booking.Count == 1 ? booking : [];
    }

    /// <summary>Connects or disconnects a tool's specialist for an agent via the orchestrator.
    /// Empty actions disconnect the specialist; any actions connect it. Every booking tool is the one bookings
    /// specialist there, so an agent never holds two. The AI service keeps agents under the workspace
    /// they were made in, so every call names this workspace, never the person.</summary>
    public async Task SetAgentAccessAsync(string workspaceId, string agentId,
        Guid connectionId, SetAgentAccessRequest request, CancellationToken ct)
    {
        ToolConnection connection = await connections.FindAsync(workspaceId, connectionId, ct)
            ?? throw new NotFoundException(ConnectionNotFound);

        string specialistId = ToolCatalog.SpecialistFor(connection.ToolId);
        if (request.Actions.Count == 0)
        {
            await orchestrator.DisconnectSpecialistAsync(workspaceId, agentId, specialistId, ct);
            logger.LogInformation(
                "agent.specialist.disconnected WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId} SpecialistId={SpecialistId}",
                workspaceId, agentId, connection.ToolId, specialistId);
            return;
        }

        await orchestrator.ConnectSpecialistAsync(workspaceId, agentId, specialistId, ct);
        logger.LogInformation(
            "agent.specialist.connected WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId} SpecialistId={SpecialistId}",
            workspaceId, agentId, connection.ToolId, specialistId);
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
        if (audit is not null)
        {
            await audit.RecordInWorkspaceAsync(workspaceId, userId, Parrot.Application.Audit.AuditActions.ToolDisconnected,
                ToolCatalog.DisplayName(connection.ToolId, connection.AccountName), ct: ct);
        }
    }

    /// <summary>Saves the AllowDoubleBooking toggle on an already-connected Google Calendar. Returns the updated connection.</summary>
    public async Task<ToolConnectionResponse> UpdateGoogleCalendarSettingsAsync(
        string workspaceId, string? userId, Guid connectionId, UpdateGoogleCalendarSettingsRequest request, CancellationToken ct)
    {
        ToolConnection connection = await connections.FindAsync(workspaceId, connectionId, ct)
            ?? throw new NotFoundException(ConnectionNotFound);

        if (connection.ToolId != ToolCatalog.GoogleCalendar || connection.Status != ToolConnectionStatus.Connected)
        {
            throw new NotFoundException(ConnectionNotFound);
        }

        GoogleCalendarConnectionSettings settings = GoogleCalendarConnectionSettings.TryParse(connection.SettingsJson) ?? new();
        settings.AllowDoubleBooking = request.AllowDoubleBooking;
        string updatedJson = settings.ToJson();

        if (!await connections.TrySaveSettingsAsync(workspaceId, connectionId, updatedJson, connection.Revision, DateTime.UtcNow, ct))
        {
            throw new ConflictException("This connection changed since it was opened. Reload and try again.");
        }

        logger.LogInformation(
            "Google Calendar settings updated. WorkspaceId={WorkspaceId} ConnectionId={ConnectionId} AllowDoubleBooking={AllowDoubleBooking} UserId={UserId}",
            workspaceId, connectionId, request.AllowDoubleBooking, userId);

        connection.SettingsJson = updatedJson;
        connection.Revision += 1;
        return ToResponse(connection);
    }

    internal static ToolConnectionResponse ToResponse(ToolConnection connection)
    {
        bool booksInChat = false;
        string? settingsJson = null;
        bool allowDoubleBooking = false;

        if (connection.ToolId == ToolCatalog.Calendly && CalendlyConnectionSettings.TryParse(connection.SettingsJson) is { Pending: false } calendly)
        {
            booksInChat = calendly.BooksInChat;
            settingsJson = connection.SettingsJson;
        }

        if (connection.ToolId == ToolCatalog.CalCom && CalComConnectionSettings.TryParse(connection.SettingsJson) is { Pending: false })
        {
            settingsJson = connection.SettingsJson;
        }

        if (connection.ToolId == ToolCatalog.GoogleCalendar)
        {
            allowDoubleBooking = GoogleCalendarConnectionSettings.TryParse(connection.SettingsJson) is { AllowDoubleBooking: true };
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
            settingsJson,
            allowDoubleBooking);
    }
}
