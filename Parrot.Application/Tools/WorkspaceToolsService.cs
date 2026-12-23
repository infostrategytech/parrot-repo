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
    IAgentBookingToolRepository bookingTools,
    IAgentOrchestratorClient orchestrator,
    IEnumerable<IToolConnector> connectors,
    IAppLogger<WorkspaceToolsService> logger,
    Parrot.Application.Audit.IAuditTrail? audit = null)
{
    // The same words for a missing row and another workspace's, so ids can't be probed.
    public const string ConnectionNotFound = "Tool connection not found.";
    public const string ConnectionChanged = "This tool changed since you opened it. Close this window and try again.";

    /// <summary>Only the owner reads this (the Tools page), so it can always manage what it reads.
    /// With agentId: that agent's tools, as the AI service has them. Without: every agent's booking tool, from Parrot's
    /// own record (the Tools page's faces and "Who can use" ticks), with no call to the AI service.</summary>
    public async Task<WorkspaceToolsResponse> GetAsync(string workspaceId, CancellationToken ct, string? agentId = null)
    {
        IReadOnlyList<ToolConnection> found = await connections.GetByWorkspaceAsync(workspaceId, ct);
        List<string> connectable = [.. connectors.Where(connector => connector.Missing() is null).Select(connector => connector.ToolId)];

        IReadOnlyList<AgentAccessResponse>? agentAccess;
        if (agentId is null)
        {
            IReadOnlyList<AgentBookingTool> chosen = await bookingTools.ListAsync(workspaceId, ct);
            agentAccess = [.. chosen.SelectMany(row => found
                .Where(c => c.ToolId == row.ToolId && c.Status == ToolConnectionStatus.Connected)
                .Select(c => new AgentAccessResponse(row.AgentId, c.Id, c.GrantedActions, "AskFirst")))];
        }
        else
        {
            agentAccess = null;
            try
            {
                IReadOnlyList<string> specialists = await orchestrator.ListAgentSpecialistsAsync(workspaceId, agentId, ct);
                string? chosen = specialists.Contains(ToolCatalog.BookingsSpecialist)
                    ? await bookingTools.FindAsync(workspaceId, agentId, ct)
                    : null;
                agentAccess = [.. specialists.SelectMany(specialistId => ToolsFor(specialistId, chosen, found))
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

    // The workspace's connections a specialist stands for. Bookings says only that the agent has a booking tool; which
    // one is the agent's own choice, or the workspace's only booking tool (the same rule booking calls follow).
    private static IEnumerable<ToolConnection> ToolsFor(string specialistId, string? chosen, IReadOnlyList<ToolConnection> found) =>
        specialistId == ToolCatalog.BookingsSpecialist
            ? ToolCatalog.BookingToolFor(chosen, found) is { } booking ? [booking] : []
            : found.Where(c => c.ToolId == specialistId);

    /// <summary>Connects or disconnects a tool's specialist for an agent via the orchestrator. Empty actions take
    /// the tool away; any actions give it. Every booking tool is the AI service's one bookings specialist, so Parrot keeps
    /// which booking tool the agent uses: giving one replaces the last, and taking away one the agent doesn't book
    /// through changes nothing. The AI service keeps agents under the workspace they were made in, so every call names
    /// this workspace, never the person.</summary>
    public async Task SetAgentAccessAsync(string workspaceId, string agentId,
        Guid connectionId, SetAgentAccessRequest request, CancellationToken ct)
    {
        ToolConnection connection = await connections.FindAsync(workspaceId, connectionId, ct)
            ?? throw new NotFoundException(ConnectionNotFound);

        bool booking = IsScheduling(connection.ToolId);
        string specialistId = ToolCatalog.SpecialistFor(connection.ToolId);
        if (request.Actions.Count == 0)
        {
            string? chosen = booking ? await bookingTools.FindAsync(workspaceId, agentId, ct) : null;
            if (chosen is not null && chosen != connection.ToolId)
            {
                logger.LogInformation(
                    "agent.specialist.kept WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId} BooksThrough={BooksThrough}",
                    workspaceId, agentId, connection.ToolId, chosen);
                return;
            }

            await orchestrator.DisconnectSpecialistAsync(workspaceId, agentId, specialistId, ct);
            if (chosen is not null) await bookingTools.TryDeleteAsync(workspaceId, agentId, chosen, ct);
            logger.LogInformation(
                "agent.specialist.disconnected WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId} SpecialistId={SpecialistId}",
                workspaceId, agentId, connection.ToolId, specialistId);
            return;
        }

        // The AI service first: it answers 404 for an agent that isn't this workspace's, so nothing is kept for it.
        await orchestrator.ConnectSpecialistAsync(workspaceId, agentId, specialistId, ct);
        string? replaced = null;
        if (booking)
        {
            replaced = await bookingTools.FindAsync(workspaceId, agentId, ct);
            await bookingTools.SetAsync(workspaceId, agentId, connection.ToolId, DateTime.UtcNow, ct);
        }

        logger.LogInformation(
            "agent.specialist.connected WorkspaceId={WorkspaceId} AgentId={AgentId} ToolId={ToolId} SpecialistId={SpecialistId} ReplacedToolId={ReplacedToolId}",
            workspaceId, agentId, connection.ToolId, specialistId, replaced == connection.ToolId ? null : replaced);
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
