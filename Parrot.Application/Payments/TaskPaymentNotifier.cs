using Parrot.Application.Tasks;
using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>
/// Tells the business about a payment the way it hears about every order from a chat: an
/// Order task in Tasks, raised by the agent that made the link, on the conversation it was
/// made in. One that needs a look (a late payment, sold-out items, the wrong amount) is urgent.
/// </summary>
public sealed class TaskPaymentNotifier(TaskService tasks) : IPaymentNotifier
{
    public async Task PaidAsync(PaymentOrder order, CancellationToken ct)
    {
        bool needsLook = order.Status != PaymentOrderStatus.Paid || order.AttentionReason is not null;

        // The rest after a deposit: the deposit's task says it's paid now, rather than a second task.
        if (order is { Instalment: PaymentInstalment.Rest, ParentOrderId: { } deposit } && !needsLook)
        {
            decimal rest = CheckoutService.FromMinor(order.PaidMinor ?? order.TotalMinor);
            if (await tasks.ChangeDepositAsync(order.WorkspaceId, order.ConnectionId, order.CustomerSender, deposit, WorkTaskActions.RestPaid,
                    p => p with { Amount = p.Amount + rest, Rest = 0, PaidAt = order.PaidAt ?? p.PaidAt }, ct))
            {
                return;
            }
        }

        string items = string.Join(", ", order.Lines.Select(l => $"{l.Quantity} x {Label(l)}"));
        string title = (needsLook ? "Payment to check: " : order.Instalment switch
        {
            PaymentInstalment.Deposit => "Deposit paid: ",
            PaymentInstalment.Rest => "Rest paid: ",
            _ => "Paid: ",
        }) + items;
        if (title.Length > 120)
        {
            title = title[..117] + "...";
        }

        List<string> details = [];
        if (order.AttentionReason is not null)
        {
            details.Add(order.AttentionReason);
        }

        details.Add($"Paid NGN {CheckoutService.FromMinor(order.PaidMinor ?? 0):N2} through Accelerate (reference {order.Reference}, transaction {order.ProviderTransactionId ?? "-"}).");
        if (order.Instalment == PaymentInstalment.Deposit && !needsLook)
        {
            details.Add($"That's the deposit. The rest, NGN {CheckoutService.FromMinor(order.RemainingMinor):N2}, is due {Instalments.RestDueWords(order)}; the customer has its link.");
        }
        if (order.Note is not null)
        {
            details.Add($"Note from the chat: {order.Note}");
        }

        if (order.CustomerEmail is not null)
        {
            details.Add($"Email: {order.CustomerEmail}");
        }

        await tasks.RaiseAsync(order.WorkspaceId, new RaiseTaskRequest(
            order.AgentId,
            nameof(WorkTaskKind.Order),
            title,
            order.ConnectionId,
            order.CustomerSender,
            CustomerName: order.CustomerName,
            CustomerContact: order.CustomerPhone,
            Summary: string.Join("\n", details),
            Lines: order.Lines.Select(l => new WorkTaskLine(Label(l), l.Quantity, CheckoutService.FromMinor(l.UnitPriceMinor))).ToList(),
            Total: CheckoutService.FromMinor(order.AgreedTotalMinor ?? order.TotalMinor),
            Urgent: needsLook), ct, Payment(order, needsLook));
    }

    public async Task RestRequestedAsync(PaymentOrder deposit, DateTime at, CancellationToken ct) =>
        await tasks.ChangeDepositAsync(deposit.WorkspaceId, deposit.ConnectionId, deposit.CustomerSender, deposit.Id, WorkTaskActions.RestRequested,
            p => p with { RestRequestedAt = at }, ct);

    // The wallet's record, for the task's payment card and the agent: kept apart from the task's status.
    private static WorkTaskPayment Payment(PaymentOrder order, bool needsLook) => new(
        needsLook ? WorkTaskPaymentState.ToCheck : WorkTaskPaymentState.Paid,
        CheckoutService.FromMinor(order.PaidMinor ?? 0),
        order.Currency,
        order.PaidAt ?? DateTime.UtcNow,
        order.Reference,
        order.ProviderTransactionId,
        order.Id,
        needsLook ? order.AttentionReason ?? "The payment doesn't match the order." : null,
        Rest: order.Instalment == PaymentInstalment.Deposit && !needsLook ? CheckoutService.FromMinor(order.RemainingMinor) : null,
        RestDueAt: order.Instalment == PaymentInstalment.Deposit ? order.RestDueAt : null);

    private static string Label(PaymentOrderLine line) => line.VariantName is null ? line.Name : $"{line.Name} ({line.VariantName})";
}
