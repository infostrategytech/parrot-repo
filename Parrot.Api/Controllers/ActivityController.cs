using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Application.Audit;
using Parrot.Application.Teams;

namespace Parrot.Api.Controllers;

/// <summary>
/// The business's activity log (Settings › Activity log): who changed what, when, and from where (the web or the
/// phone app). Read-only, and the owner's alone. The same for the web and the app.
/// </summary>
[ApiController]
[Route("api/activity")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Monitor(Area = "activity")]
public sealed class ActivityController(AuditTrail audit) : ControllerBase
{
    private WorkspaceAccess Access => HttpContext.WorkspaceAccess();

    [HttpGet]
    [RequirePermission(WorkspacePermissions.TeamManage)]
    [EndpointSummary("The business's activity log, newest first")]
    [EndpointDescription("Every business the owner has shares one log (it belongs to the owner, as the team does). Narrow it with search (who, what it was done to, a detail), actorId (\"system\" for yára itself), area (team, security, business, channels, tools…) and days (1, 7, 30). offset and limit page it (limit up to 200). actors lists everyone in the whole log, for a Who filter. client says where each change was made from: web, mobile or unknown.")]
    [ProducesResponseType(typeof(AuditPageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AuditPageResponse>> ListAsync(
        [FromQuery] string? search,
        [FromQuery] string? actorId,
        [FromQuery] string? area,
        [FromQuery] int? days,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 15,
        CancellationToken ct = default) =>
        Ok(await audit.ListAsync(Access, new AuditQuery(search, actorId, area, days, offset, limit), ct));
}
