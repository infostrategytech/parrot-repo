using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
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
public sealed class ToolsController(WorkspaceToolsService tools) : ControllerBase
{
    private string WorkspaceId => User.WorkspaceId() ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet]
    [EndpointSummary("This workspace's tools")]
    [EndpointDescription("connections: the tools connected (status SetupIncomplete, Connected or NeedsAttention; granted: the action ids the provider allowed). canManage: the caller may connect and disconnect them. connectable: the tool ids that can be connected now.")]
    [ProducesResponseType(typeof(WorkspaceToolsResponse), StatusCodes.Status200OK)]
    public async Task<ActionResult<WorkspaceToolsResponse>> GetTools(CancellationToken ct) =>
        Ok(await tools.GetAsync(WorkspaceId, HttpContext.WorkspaceAccess().Can(WorkspacePermissions.WorkspaceManage), ct));

    [HttpDelete("connections/{connectionId:guid}")]
    [EndpointSummary("Disconnect a tool")]
    [EndpointDescription("Removes the connection. Events it already made stay in the provider. expectedRevision is the connection's revision last read: a change made meanwhile is a 409. A connection that isn't this workspace's is a 404, the same as one that doesn't exist.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Disconnect(Guid connectionId, [FromQuery] int expectedRevision, CancellationToken ct)
    {
        await tools.DisconnectAsync(WorkspaceId, User.UserId(), connectionId, expectedRevision, ct);
        return NoContent();
    }
}
