using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.Security;
using Parrot.Application.Payments;
using Parrot.Application.Teams;
using Parrot.Domain.Exceptions;

namespace Parrot.Api.Controllers;

/// <summary>
/// The current workspace's payment orders that never heard back from Accelerate, and asking Accelerate to confirm
/// one. The workspace is always the session's.
/// </summary>
[ApiController]
[Route("api/payments/orders")]
[Authorize]
[Monitor(Area = "payments")]
public sealed class PaymentOrdersController(PaymentConfirmationService payments) : ControllerBase
{
    private string WorkspaceId => User.WorkspaceId() ?? throw new UnauthorizedException("Sign in to continue.");

    [HttpGet("unconfirmed")]
    [RequirePermission(WorkspacePermissions.WorkspaceManage)]
    [EndpointSummary("Payments to confirm")]
    [EndpointDescription("Orders from the last 30 days that got a payment link but were never recorded paid, newest first. state is waiting (the link is open), expired or replaced. Confirm one to ask Accelerate whether it was paid.")]
    [ProducesResponseType(typeof(IReadOnlyList<UnconfirmedPayment>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UnconfirmedPayment>>> Unconfirmed(CancellationToken ct) =>
        Ok(await payments.ListUnconfirmedAsync(WorkspaceId, ct));

    [HttpPost("{orderId:guid}/confirm")]
    [RequirePermission(WorkspacePermissions.WorkspaceManage)]
    [EndpointSummary("Confirm a payment with Accelerate")]
    [EndpointDescription("Asks Accelerate whether the order was paid. If it was, the payment is recorded as Accelerate's webhook would have: the wallet is credited with what Accelerate says was paid, the stock comes off and an Order task is raised. paid says whether it's now recorded; message says what happened, in words for the business.")]
    [ProducesResponseType(typeof(PaymentConfirmation), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<PaymentConfirmation>> Confirm(Guid orderId, CancellationToken ct)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        try
        {
            return Ok(await payments.ConfirmAsync(WorkspaceId, orderId, userId, ct));
        }
        catch (CheckoutNotFoundException)
        {
            throw new NotFoundException("There's no such order in this workspace.");
        }
        catch (CheckoutRefusedException ex)
        {
            throw new ValidationException(ex.Message);
        }
        catch (CheckoutUnavailableException ex)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse { ErrorCode = "TRY_AGAIN", Message = ex.Message });
        }
    }
}
