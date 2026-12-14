namespace Parrot.Mobile.Components.Features.Overview;

/// <summary>
/// Money today for the Overview: what came in through payment links in the chat, and what's still waiting. The API has
/// no such read yet (see the Overview backend request), so the real app says nothing about money beyond the way to set
/// it up; the demo shows what it would report.
/// </summary>
public interface IOverviewMoneySource
{
    bool Available { get; }
    Task<OverviewMoney?> TodayAsync(string workspace, CancellationToken token);
}

public sealed class UnavailableOverviewMoneySource : IOverviewMoneySource
{
    public bool Available => false;
    public Task<OverviewMoney?> TodayAsync(string workspace, CancellationToken token) => Task.FromResult<OverviewMoney?>(null);
}

/// <summary>
/// The real app's money today, from the wallet (designer, 9 December 2026): payments that came in today and checkout links
/// still waiting. A workspace that has never been paid through the chat gets nothing, so the Overview keeps "Get paid".
/// Someone who may not see the wallet gets nothing either.
/// </summary>
public sealed class WalletOverviewMoneySource(Parrot.Mobile.AppHost.IMobileWallet wallet) : IOverviewMoneySource
{
    public bool Available => wallet.Available;

    public async Task<OverviewMoney?> TodayAsync(string workspace, CancellationToken token)
    {
        try
        {
            var balanceRead = wallet.ReadAsync(token);
            var paidRead = wallet.EntriesAsync(1, 100, "Credit", "Success", token);
            var linksRead = wallet.LinksAsync(token);
            await Task.WhenAll(balanceRead, paidRead, linksRead);
            var waiting = (await linksRead).Where(link => link.Waiting).ToList();
            if ((await balanceRead).TotalIn == 0 && waiting.Count == 0) return null;
            var today = DateOnly.FromDateTime(DateTime.Now);
            var payments = (await paidRead).Items.Where(entry => Parrot.Mobile.AppHost.MobileWalletWords.Day(entry.CreatedAt) == today)
                .Select(entry =>
                {
                    var (who, what) = Parrot.Mobile.AppHost.MobileWalletWords.Split(entry.Description);
                    return new OverviewPayment(who, what, entry.Amount, true, Parrot.Mobile.AppHost.MobileWalletWords.Time(entry.CreatedAt), "");
                })
                .Concat(waiting.Select(link => new OverviewPayment(string.IsNullOrWhiteSpace(link.CustomerName) ? "A customer" : link.CustomerName,
                    link.Items, link.Total, false, "Sent " + Parrot.Mobile.AppHost.MobileWalletWords.Time(link.CreatedAt), "")))
                .ToList();
            return new(payments.Where(p => p.Paid).Sum(p => p.Amount), payments.Count(p => p.Paid), payments.Where(p => !p.Paid).Sum(p => p.Amount),
                payments.Count(p => !p.Paid), payments.Count, payments);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or UnauthorizedAccessException
            or Parrot.Mobile.AppHost.MobileWalletForbiddenException or System.Text.Json.JsonException || error is OperationCanceledException && !token.IsCancellationRequested)
        { return null; }
    }
}
