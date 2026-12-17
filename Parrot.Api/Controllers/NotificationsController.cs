using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Security;
using Parrot.Application.Notifications;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// The bell: your notifications in the workspace you're working in, newest first. Each person reads only their own.
/// When one is added, read or done, your open pages get <c>notificationsChanged</c> on the messaging hub and read again.
/// </summary>
[ApiController]
[Authorize]
[Route("api/notifications")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class NotificationsController(NotificationService notifications) : ControllerBase
{
    private string Workspace => User.WorkspaceId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    private string Me => User.UserId()
        ?? throw new UnauthorizedException("Sign in to continue.");

    /// <summary>Your newest notifications (50 unless <paramref name="take"/> says, at most 200).</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<Parrot.Web.Features.Notifications.NotificationItem>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] int? take, CancellationToken cancellationToken = default) =>
        Ok(await notifications.ListAsync(Me, Workspace, take, cancellationToken));

    /// <summary>How many are unread and not yet done: the number on the bell.</summary>
    [HttpGet("unread-count")]
    [ProducesResponseType<Parrot.Web.Features.Notifications.UnreadNotifications>(StatusCodes.Status200OK)]
    public async Task<IActionResult> UnreadCount(CancellationToken cancellationToken = default) =>
        Ok(await notifications.UnreadAsync(Me, Workspace, cancellationToken));

    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(Guid id, CancellationToken cancellationToken = default) =>
        await notifications.MarkReadAsync(Me, Workspace, id, cancellationToken)
            ? NoContent()
            : throw new NotFoundException("That notification isn't yours, or it's gone.");

    [HttpPost("read-all")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken = default)
    {
        await notifications.MarkReadAsync(Me, Workspace, null, cancellationToken);
        return NoContent();
    }
}
