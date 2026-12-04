namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>
/// The workspace's currency, as a code ("NGN"), for the demo's test replies to name prices in it. The web's
/// WorkspaceCurrency provides it; the phone has none yet, so replies there use the price's own currency.
/// </summary>
public interface IWorkspaceCurrencyCode
{
    string? Code { get; }
}
