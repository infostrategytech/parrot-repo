using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Application.Contracts.Tools;
using Parrot.Application.Teams;
using Parrot.Application.Tools;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// The session's workspace's tools: the apps it connected, such as Google Calendar. The workspace is always the
/// session's, never one named in the request. Like the Tools page, these are the owner's.
/// </summary>
[ApiController]
[Route("api/tools")]
[Authorize]
[RequirePermission(WorkspacePermissions.WorkspaceManage)]
public sealed class ToolsController(WorkspaceToolsService tools, ToolSetupService setups) : ControllerBase
{
    private string WorkspaceId => User.WorkspaceId() ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet]
    [EndpointSummary("This workspace's tools")]
    [EndpointDescription("connections: the tools connected. agentId (optional): also return agentAccess for that agent, populated from the orchestrator — the specialist tool ids currently connected to it.")]
    [ProducesResponseType(typeof(WorkspaceToolsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<WorkspaceToolsResponse>> GetTools([FromQuery] string? agentId, CancellationToken ct) =>
        Ok(await tools.GetAsync(WorkspaceId, ct, User.UserId(), agentId));

    [HttpPut("agents/{agentId}/{connectionId:guid}")]
    [EndpointSummary("Connect or disconnect a tool for an agent")]
    [EndpointDescription("Empty actions disconnect the specialist from the agent in the orchestrator; any actions connect it. The connection must belong to this workspace.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> SetAgentAccess(string agentId, Guid connectionId,
        [FromBody] SetAgentAccessRequest request, CancellationToken ct)
    {
        await tools.SetAgentAccessAsync(WorkspaceId, User.UserId()!, agentId, connectionId, request, ct);
        return NoContent();
    }

    [HttpPost("setups")]
    [EndpointSummary("Start connecting a tool")]
    [EndpointDescription("toolId: only google-calendar so far. Makes the workspace's connection (setup incomplete) the first time. authorizationUrl: where to send the browser to sign in with Google; null when the tool is connected and signInAgain is false. Google sends the browser back to the web app's callback page, which finishes it through setups/complete.")]
    [ProducesResponseType(typeof(ToolSetupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ToolSetupResponse>> BeginSetup([FromBody] BeginToolSetupRequest request, CancellationToken ct) =>
        Ok(await setups.BeginAsync(WorkspaceId, User.UserId(), request, ct));

    [HttpPost("setups/complete")]
    [Monitor(Area = "tools", SlowMs = 3000)] // a round trip to Google
    [EndpointSummary("Finish a provider sign-in")]
    [EndpointDescription("The web app's callback page passes on what Google gave it (code, state, error) with the person's own session. Only the person who started the sign-in, in the same workspace, can finish it; anyone else gets refused and Google's code is never used. result: allowed, refused or expired; setupId: the connection to carry on with.")]
    [ProducesResponseType(typeof(ToolSignInResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<ToolSignInResponse>> CompleteSignIn([FromBody] CompleteToolSignInRequest request, CancellationToken ct) =>
        Ok(await setups.CompleteAsync(WorkspaceId, User.UserId(), request, ct));

    [HttpGet("setups/{setupId:guid}")]
    [EndpointSummary("Where connecting a tool has got to")]
    [EndpointDescription("authorized: the provider allowed it; accountName: the account signed in; resources: where events go. A setup that isn't this workspace's is a 404, the same as one that doesn't exist.")]
    [ProducesResponseType(typeof(ToolSetupResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ToolSetupResponse>> GetSetup(Guid setupId, CancellationToken ct) =>
        Ok(await setups.GetAsync(WorkspaceId, setupId, ct));

    [HttpPost("setups/{setupId:guid}/configure")]
    [EndpointSummary("Finish connecting a tool")]
    [EndpointDescription("Marks the connection connected once the provider has allowed it. expectedRevision is the connectionRevision last read: a change made meanwhile is a 409.")]
    [ProducesResponseType(typeof(ToolConnectionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ToolConnectionResponse>> ConfigureSetup(Guid setupId, [FromBody] ConfigureToolRequest request, CancellationToken ct) =>
        Ok(await setups.ConfigureAsync(WorkspaceId, User.UserId(), setupId, request, ct));

    [HttpPut("connections/{connectionId:guid}/google-calendar/settings")]
    [EndpointSummary("Update Google Calendar settings")]
    [EndpointDescription("Updates settings on an already-connected Google Calendar. AllowDoubleBooking: when true, the booking guard is bypassed so overlapping events are allowed.")]
    [ProducesResponseType(typeof(ToolConnectionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ToolConnectionResponse>> UpdateGoogleCalendarSettings(Guid connectionId,
        [FromBody] UpdateGoogleCalendarSettingsRequest request, CancellationToken ct) =>
        Ok(await tools.UpdateGoogleCalendarSettingsAsync(WorkspaceId, User.UserId(), connectionId, request, ct));

    [HttpDelete("connections/{connectionId:guid}")]
    [EndpointSummary("Disconnect a tool")]
    [EndpointDescription("Removes the connection and its token. Events it already made stay in the provider. expectedRevision is the connection's revision last read: a change made meanwhile is a 409. A connection that isn't this workspace's is a 404, the same as one that doesn't exist.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Disconnect(Guid connectionId, [FromQuery] int expectedRevision, CancellationToken ct)
    {
        await tools.DisconnectAsync(WorkspaceId, User.UserId(), connectionId, expectedRevision, ct);
        return NoContent();
    }
}
