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
/// The current workspace's payment orders that never heard back from Accelerate, and marking one paid by hand once
/// the business has seen the money in its Accelerate account. The workspace is always the session's.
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
    [EndpointDescription("Orders from the last 30 days that got a payment link but were never recorded paid, newest first. state is waiting (the link is open), expired or replaced. Check each against the Accelerate account before marking it paid.")]
    [ProducesResponseType(typeof(IReadOnlyList<UnconfirmedPayment>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<UnconfirmedPayment>>> Unconfirmed(CancellationToken ct) =>
        Ok(await payments.ListUnconfirmedAsync(WorkspaceId, ct));

    [HttpPost("{orderId:guid}/mark-paid")]
    [RequirePermission(WorkspacePermissions.WorkspaceManage)]
    [EndpointSummary("Mark an order paid by hand")]
    [EndpointDescription("For a payment that shows in the Accelerate account but never reached Parrot. The order becomes paid for the customer, the agent and the stock; the wallet is credited only when Accelerate confirms it. Marking an order already paid changes nothing.")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> MarkPaid(Guid orderId, CancellationToken ct)
    {
        string userId = User.UserId() ?? throw new UnauthorizedException("Sign in to continue.");
        WebhookOutcome outcome;
        try
        {
            outcome = await payments.MarkPaidAsync(WorkspaceId, orderId, userId, ct);
        }
        catch (CheckoutNotFoundException)
        {
            throw new NotFoundException("There's no such order in this workspace.");
        }
        catch (CheckoutRefusedException ex)
        {
            throw new ValidationException(ex.Message);
        }

        return outcome == WebhookOutcome.TryAgain
            ? StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse { ErrorCode = "TRY_AGAIN", Message = "The stock couldn't be updated just now. Try again in a minute." })
            : NoContent();
    }
}
