using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Security;
using Parrot.Application.Contracts.SavedReplies;
using Parrot.Application.SavedReplies;
using Parrot.Application.Teams;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/saved-replies")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[RequirePermission(WorkspacePermissions.ConversationsView)]
public sealed class SavedRepliesController(SavedReplyService service) : ControllerBase
{
    private string BusinessId => User.WorkspaceId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private string UserId => User.UserId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, CancellationToken cancellationToken) =>
        Ok(await service.ListAsync(BusinessId, q, cancellationToken));

    [HttpPost]
    [RequirePermission(WorkspacePermissions.ConversationsReply)]
    public async Task<IActionResult> Create([FromBody] SavedReplyRequest request, CancellationToken cancellationToken) =>
        Ok(await service.CreateAsync(BusinessId, UserId, request, cancellationToken));

    [HttpPut("{id}")]
    [RequirePermission(WorkspacePermissions.ConversationsReply)]
    public async Task<IActionResult> Update(string id, [FromBody] SavedReplyRequest request, CancellationToken cancellationToken) =>
        Ok(await service.UpdateAsync(BusinessId, id, request, cancellationToken));

    [HttpDelete("{id}")]
    [RequirePermission(WorkspacePermissions.ConversationsReply)]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken)
    {
        await service.DeleteAsync(BusinessId, id, cancellationToken);
        return NoContent();
    }
}
