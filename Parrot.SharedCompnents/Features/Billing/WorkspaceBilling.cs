namespace Parrot.SharedComponents.Features.Billing;

public enum BillingAccess { Available, Unavailable, Forbidden }
public enum BillingInvoiceStatus { Paid, Pending, Failed }
public sealed record BillingAmount(decimal Amount, string Currency);
public sealed record BillingPlanOption(string Id, string Name, BillingAmount? MonthlyPrice, IReadOnlyList<string> Features);
public sealed record BillingSubscription(string PlanId, string Name, string Description, string Status,
    DateOnly PeriodStart, DateOnly PeriodEnd, DateOnly? RenewsOn, string Cycle,
    int? ConversationsUsed, int? ConversationLimit, int? ActiveAgents);
public sealed record BillingInvoice(string Id, BillingAmount Total, DateOnly IssuedOn, BillingInvoiceStatus Status);
public sealed record WorkspaceBillingOverview(BillingAccess Access, string WorkspaceId,
    BillingSubscription? Subscription = null, IReadOnlyList<BillingPlanOption>? Plans = null,
    IReadOnlyList<BillingInvoice>? RecentInvoices = null, bool IsPreview = false);

/// <summary>Workspace-scoped, permission-checked billing read model. Amounts retain their invoice/plan currency,
/// independently of the business's currency for new sales. No checkout, price calculation or payment mutations.</summary>
public interface IWorkspaceBilling
{
    Task<WorkspaceBillingOverview> ReadAsync(string workspaceId, CancellationToken token);
}

public sealed class UnavailableWorkspaceBilling : IWorkspaceBilling
{
    public Task<WorkspaceBillingOverview> ReadAsync(string workspaceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(new WorkspaceBillingOverview(BillingAccess.Unavailable, workspaceId));
    }
}
