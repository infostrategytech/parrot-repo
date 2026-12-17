using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>Step 2 (designer, 23 November 2026): a long-press's quick changes, and choosing several items with the web's
/// bulk changes (Mark as, Move to category, Change prices, Delete). Nothing on the list changes until it's saved; a
/// failure says so and the list shows what was really saved.</summary>
public partial class ProductsPage
{
    [Inject] private IJSRuntime JS { get; set; } = default!;

    private bool _selecting, _bulkBusy;
    private readonly HashSet<string> _chosen = [];
    private CatalogEntry? _menu;
    private List<CatalogEntry> _deleting = [];
    private PriceAdjustment? _adjust;
    private string? _price;
    private Input? _priceField, _byField;
    private IJSObjectReference? _module, _binding;
    private DotNetObjectReference<ProductsPage>? _self;

    private static string AnchorFor(string id) => "mobile-product-" + string.Concat(id.Where(char.IsLetterOrDigit));

    // ── Long-press ───────────────────────────────────────────────────────────────────────────────────────────
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // Nothing yet: the card holds the ways to add, so the round + hides (designer, 16 December 2026).
        Host.SetActionInCard(Parrot.Mobile.AppHost.MobileRoutes.Products, Connected && _items is { Count: 0 });
        if (!firstRender || !Connected) return;
        try
        {
            _module = await JS.InvokeAsync<IJSObjectReference>("import", _life.Token, "./_content/Parrot.SharedComponents/js/mobile-inbox.js");
            _self = DotNetObjectReference.Create(this);
            _binding = await _module.InvokeAsync<IJSObjectReference>("bindQueue", _life.Token, _section, _self, nameof(ItemHeld));
        }
        catch (Exception error) when (error is JSException or OperationCanceledException or JSDisconnectedException or ObjectDisposedException) { }
    }

    // While choosing, a long-press chooses too, as a tap does; otherwise it opens the item's quick changes.
    [JSInvokable]
    public Task ItemHeld(string id) => InvokeAsync(() =>
    {
        if (_items?.FirstOrDefault(item => item.Id == id) is not { } item) return;
        if (_selecting) Toggle(id);
        else _menu = item;
        StateHasChanged();
    });

    private async Task ReleaseHoldAsync()
    {
        try { if (_binding is not null) { await _binding.InvokeVoidAsync("dispose"); await _binding.DisposeAsync(); } if (_module is not null) await _module.DisposeAsync(); }
        catch (Exception error) when (error is JSDisconnectedException or JSException or ObjectDisposedException or TaskCanceledException) { }
        _self?.Dispose();
    }

    private Task MarkFromMenuAsync(ItemAvailability choice)
    {
        var item = _menu; _menu = null;
        return item is null ? Task.CompletedTask : MarkOneAsync(item, choice);
    }

    // As the row's sheet: available with none counted asks for a count first; the rest saves at once, with Undo.
    private async Task MarkOneAsync(CatalogEntry item, ItemAvailability choice)
    {
        if (choice == ItemAvailability.Available && ItemGuide.CountsStock(item) && (item.Stock ?? 0) <= 0) { OpenAvailability(item); _needStock = true; _stock = string.Empty; return; }
        var before = item.Copy();
        var changed = item.Copy();
        changed.IsHidden = choice == ItemAvailability.Hidden;
        if (choice != ItemAvailability.Hidden) changed.IsAvailable = choice == ItemAvailability.Available;
        if (!await SaveManyAsync([changed], "We couldn't change that. Check your connection and try again.")) return;
        var said = choice switch
        {
            ItemAvailability.Hidden => $"{item.Name} is hidden.",
            ItemAvailability.SoldOut => $"{item.Name} is {ItemGuide.AvailabilityName(ItemAvailability.SoldOut, item.Kind).ToLowerInvariant()}.",
            _ when before.IsHidden => $"{item.Name} is shown again.",
            _ => $"{item.Name} is {ItemGuide.AvailabilityName(ItemAvailability.Available, item.Kind).ToLowerInvariant()}.",
        };
        Toasts.Show(new ToastMessage(said, ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => PutBackAsync([before]))));
    }

    // ── A new price for one item ─────────────────────────────────────────────────────────────────────────────
    private void OpenPrice()
    {
        if (_menu is not { } item) return;
        _menu = null;
        // An item with variants changes its prices on its page, where each variant is.
        if (item.HasOptions) { Nav.NavigateTo(Parrot.Mobile.AppHost.MobileRoutes.ProductPage(item.Id)); return; }
        _held = item;
        _price = item.Price is { } price ? ItemEditor.Grouped(price.ToString(CultureInfo.InvariantCulture)) : null;
        _sheetError = null;
        _sheet = ListSheet.Price;
    }

    private async Task SavePriceAsync(CatalogEntry item)
    {
        if (ItemEditor.Money(_price) is not { } amount) { _sheetError = "Enter a positive price with up to 2 decimal places."; return; }
        var before = item.Copy();
        var changed = item.Copy();
        changed.Price = amount;
        if (changed.PriceType == PriceType.OnRequest) changed.PriceType = PriceType.Fixed;
        _sheet = ListSheet.None;
        if (!await SaveManyAsync([changed], "We couldn't change the price. Check your connection and try again.")) return;
        Toasts.Show(new ToastMessage($"{item.Name} is {PriceWords.For(changed).Main} now.", "Customers are told the new price from now on.", ToastStatus.Success, "Undo",
            () => _ = InvokeAsync(() => PutBackAsync([before]))));
        _held = null;
    }

    // ── Choosing several ─────────────────────────────────────────────────────────────────────────────────────
    private List<CatalogEntry> Chosen => [.. (_items ?? []).Where(item => _chosen.Contains(item.Id))];
    private bool AllChosen => Shown.Count > 0 && Shown.All(item => _chosen.Contains(item.Id));
    private string ChosenLine => _chosen.Count == 0 ? "Choose items" : $"{_chosen.Count} chosen";

    private void StartChoosing(CatalogEntry? first)
    {
        _menu = null; _sheet = ListSheet.None;
        _selecting = true;
        _chosen.Clear();
        if (first is not null) _chosen.Add(first.Id);
        Host.SetPageFooter(true);
    }

    private void StopChoosing()
    {
        _selecting = false;
        _chosen.Clear();
        Host.SetPageFooter(false);
    }

    private void Toggle(string id) { if (!_chosen.Remove(id)) _chosen.Add(id); }

    private void ToggleAll()
    {
        if (AllChosen) _chosen.Clear();
        else _chosen.UnionWith(Shown.Select(item => item.Id));
    }

    private async Task MarkManyAsync(ItemAvailability choice)
    {
        var items = Chosen.Where(Live).ToList();
        _sheet = ListSheet.None;
        if (items.Count == 0) return;
        var before = items.Select(item => item.Copy()).ToList();
        var changed = items.Select(item =>
        {
            var copy = item.Copy();
            copy.IsHidden = choice == ItemAvailability.Hidden;
            if (choice != ItemAvailability.Hidden) copy.IsAvailable = choice == ItemAvailability.Available;
            return copy;
        }).ToList();
        if (!await SaveManyAsync(changed, "We couldn't change them all. Check your connection and try again.")) return;
        StopChoosing();
        var one = items.Count == 1;
        var stillOut = choice == ItemAvailability.Available ? (_items ?? []).Count(item => items.Any(chosen => chosen.Id == item.Id) && !ItemGuide.InStock(item)) : 0;
        var done = items.Count - stillOut;
        var said = choice switch
        {
            ItemAvailability.Available when stillOut > 0 => $"{Plural(done)} {(done == 1 ? "is" : "are")} available. {Plural(stillOut)} {(stillOut == 1 ? "stays" : "stay")} sold out until you add how many are left.",
            ItemAvailability.Available => $"{Plural(items.Count)} {(one ? "is" : "are")} available.",
            ItemAvailability.SoldOut => $"{Plural(items.Count)} {(one ? "is" : "are")} unavailable.",
            _ => $"{Plural(items.Count)} {(one ? "is" : "are")} hidden. Customers won't be offered {(one ? "it" : "them")}.",
        };
        Toasts.Show(new ToastMessage(said, ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => PutBackAsync(before))));
    }

    private async Task MoveManyAsync(string category)
    {
        var items = Chosen;
        _sheet = ListSheet.None;
        if (items.Count == 0) return;
        var before = items.Select(item => item.Copy()).ToList();
        var changed = items.Select(item => { var copy = item.Copy(); copy.Group = category; return copy; }).ToList();
        if (!await SaveManyAsync(changed, "We couldn't move them all. Check your connection and try again.")) return;
        StopChoosing();
        Toasts.Show(new ToastMessage(category.Length > 0 ? $"{Plural(items.Count)} moved to {category}." : $"{Plural(items.Count)} {(items.Count == 1 ? "has" : "have")} no category now.",
            ActionLabel: "Undo", OnAction: () => _ = InvokeAsync(() => PutBackAsync(before))));
    }

    private void OpenPrices()
    {
        _adjust = new PriceAdjustment(Chosen);
        _sheetError = null;
        _sheet = ListSheet.Prices;
    }

    private async Task ApplyPricesAsync()
    {
        if (_adjust is not { } adjust) return;
        var changes = adjust.Changes;
        if (changes.Count == 0) { _sheetError = "This adjustment doesn't change any prices. Try a different amount."; return; }
        var before = changes.Select(change => change.Before.Copy()).ToList();
        _sheet = ListSheet.None; _adjust = null;
        if (!await SaveManyAsync([.. changes.Select(change => change.After)], "We couldn't change them all. Check your connection and try again.")) return;
        StopChoosing();
        Toasts.Show(new ToastMessage(changes.Count == 1 ? $"{changes[0].Before.Name} is {changes[0].Now} now." : $"New prices for {Plural(changes.Count)}.",
            "Customers are told the new prices from now on.", ToastStatus.Success, "Undo", () => _ = InvokeAsync(() => PutBackAsync(before))));
    }

    // ── Deleting, one or several ─────────────────────────────────────────────────────────────────────────────
    private void AskDelete(CatalogEntry? one)
    {
        _deleting = one is not null ? [one] : Chosen;
        _menu = null;
        if (_deleting.Count > 0) _sheet = ListSheet.Delete;
    }

    private async Task DeleteAsync()
    {
        if (_bulkBusy || _deleting.Count == 0) return;
        _bulkBusy = true;
        var gone = 0;
        try
        {
            foreach (var item in _deleting) { await Store.DeleteAsync(item.Id, _life.Token); gone++; }
            _sheet = ListSheet.None;
            Toasts.Show(gone == 1 ? $"{_deleting[0].Name} is deleted." : $"{Plural(gone)} deleted.");
            StopChoosing();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _sheet = ListSheet.None;
            Toasts.ShowError(gone == 0 ? "We couldn't delete that. Check your connection and try again." : $"{Plural(gone)} deleted, but not the rest. Check your connection and try again.");
        }
        finally { _bulkBusy = false; _deleting = []; await ReadAsync(); }
    }

    // ── Saving several, and Undo ─────────────────────────────────────────────────────────────────────────────
    private async Task<bool> SaveManyAsync(IReadOnlyList<CatalogEntry> changed, string failed)
    {
        if (_bulkBusy) return false;
        _bulkBusy = true;
        foreach (var item in changed) _saving.Add(item.Id);
        try
        {
            foreach (var item in changed) await Store.SaveAsync(item, _life.Token);
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            if (!_disposed) Toasts.ShowError(failed);
            return false;
        }
        finally
        {
            foreach (var item in changed) _saving.Remove(item.Id);
            _bulkBusy = false;
            await ReadAsync();
        }
    }

    private async Task PutBackAsync(IReadOnlyList<CatalogEntry> before)
    {
        if (await SaveManyAsync(before, "We couldn't undo that. Check your connection and try again.")) Toasts.Show("Put back as it was.");
        StateHasChanged();
    }
}
