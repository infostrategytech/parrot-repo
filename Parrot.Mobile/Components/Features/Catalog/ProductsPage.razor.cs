using System.Globalization;
using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>The phone's Products list (designer, 23 November 2026): the web's views, order, search, categories and
/// availability changes, with the same rules and words (ItemGuide, PriceWords, AgentKnowledge).</summary>
public partial class ProductsPage
{
    [Inject] private ICatalogStore Store { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private IOfferingDiscovery Discovery { get; set; } = default!;
    [Inject] private ProductImport Import { get; set; } = default!;
    private List<SocialPost> _recentPosts = [];

    // New posts: found on the connected channels, not yet brought in or put off, and not old (the web's rule).
    private List<SocialPost> NewPosts => [.. _recentPosts.Where(post => PostDraft.IsNew(post, _items ?? [], [.. Import.Brought, .. Import.Seen]))];
    private void DismissNewPosts() => Import.Seen.UnionWith(NewPosts.Select(post => post.Id));

    private async Task FindNewPostsAsync()
    {
        if (!Discovery.CanReadPosts) return;
        try
        {
            var recent = await Discovery.ListRecentPostsAsync(_life.Token);
            _recentPosts = [.. recent.Concat(DemoPosts.More).Where(post => PostChannels.Social.Contains(post.Channel)).DistinctBy(post => post.Id).OrderBy(post => post.DaysAgo)];
        }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or OperationCanceledException) { _recentPosts = []; }
    }

    // Posts, a link or a price list photo: their own page, then the review list.
    private void Bring(string from) { _sheet = ListSheet.None; Import.Clear(); Nav.NavigateTo(MobileRoutes.ImportFrom(from)); }

    private enum ItemView { All, Available, SoldOut, Hidden, Drafts }
    private enum ListSheet { None, Availability, Category, Add, Price, MarkMany, MoveMany, Prices, Delete, Manage, MoveTo }
    private sealed record Section(string Name, List<CatalogEntry> Items);

    private static readonly ItemView[] Views = [ItemView.All, ItemView.Available, ItemView.SoldOut, ItemView.Hidden, ItemView.Drafts];
    // The views the row shows: the three always there, the others while they have items (or are open).
    private List<ItemView> ShownViews => [.. Views.Where(view => view is ItemView.All or ItemView.Available or ItemView.Drafts || Count(view) > 0 || _view == view)];
    private static readonly ItemAvailability[] Choices = [ItemAvailability.Available, ItemAvailability.SoldOut, ItemAvailability.Hidden];

    private readonly CancellationTokenSource _life = new();
    private List<CatalogEntry>? _items;
    private List<string> _categories = [];
    private ItemView _view = ItemView.All;
    private ListSheet _sheet;
    private string _search = "";
    private string? _category, _error, _stock, _sheetError;
    private bool _needsLook, _needStock, _disposed, _byCategory;
    private ElementReference _section;
    private CatalogEntry? _held;
    private readonly HashSet<string> _saving = [];

    private bool Connected => Store is not UnavailableCatalogStore;

    // ── What shows (the web's views) ─────────────────────────────────────────────────────────────────────────
    private static bool Live(CatalogEntry item) => !CatalogReadiness.IsDraft(item);

    private static bool Matches(CatalogEntry item, ItemView view) => view switch
    {
        ItemView.Available => Live(item) && !item.IsHidden && ItemGuide.InStock(item),
        ItemView.SoldOut => Live(item) && !item.IsHidden && !ItemGuide.InStock(item),
        ItemView.Hidden => Live(item) && item.IsHidden,
        ItemView.Drafts => CatalogReadiness.IsDraft(item),
        _ => Live(item),
    };

    private static string ViewLabel(ItemView view) => view switch
    {
        ItemView.Available => "Available", ItemView.SoldOut => "Unavailable", ItemView.Hidden => "Hidden", ItemView.Drafts => "Drafts", _ => "All",
    };

    private int Count(ItemView view) => (_items ?? []).Count(item => Matches(item, view));
    private static bool InCategory(CatalogEntry item, string category) => string.Equals(item.Group, category, StringComparison.CurrentCultureIgnoreCase);
    private int CountIn(string category) => (_items ?? []).Count(item => Live(item) && InCategory(item, category));
    private static string Plural(int count) => count == 1 ? "1 item" : $"{count} items";

    // Live items the agent couldn't fully use. Drafts and hidden items are out of its search anyway.
    private List<CatalogEntry> NeedingLook => [.. (_items ?? []).Where(item => Live(item) && !item.IsHidden && AgentKnowledge.NeedsLook(item))];
    private bool NeedsLookOn => _needsLook && NeedingLook.Count > 0;

    private bool Filtering => _search.Trim().Length > 0 || _category is not null || NeedsLookOn;

    private List<CatalogEntry> Shown
    {
        get
        {
            var query = _search.Trim();
            return [.. (_items ?? [])
                .Where(item => Matches(item, _view))
                .Where(item => !NeedsLookOn || AgentKnowledge.NeedsLook(item))
                .Where(item => _category is null || InCategory(item, _category))
                .Where(item => query.Length == 0 || $"{item.Name} {item.Description} {item.Group} {string.Join(" ", item.OtherNames)}".Contains(query, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
    }

    // By category, in the business's own order, then what has none (as the web).
    private List<Section> Sections
    {
        get
        {
            var shown = Shown;
            var sections = _categories.Select(category => new Section(category, [.. shown.Where(item => InCategory(item, category))]))
                .Where(section => section.Items.Count > 0).ToList();
            var loose = shown.Where(item => item.Group.Length == 0 || !_categories.Any(category => InCategory(item, category))).ToList();
            if (loose.Count > 0) sections.Add(new Section("No category", loose));
            return sections;
        }
    }

    private void OpenRow(CatalogEntry item)
    {
        if (_selecting) { Toggle(item.Id); return; }
        Nav.NavigateTo(MobileRoutes.ProductPage(item.Id));
    }

    private string EmptyTitle => Filtering ? "Nothing matches" : _view switch
    {
        ItemView.Drafts => "No drafts yet", ItemView.Hidden => "Nothing hidden", ItemView.SoldOut => "Nothing sold out", _ => "Nothing here yet",
    };

    private string EmptyText => Filtering ? "Try another word, or show all your items." : _view switch
    {
        ItemView.Drafts => "Save an unfinished item as a draft and return to it here.",
        ItemView.Hidden => "Items you hide are kept here, for later.",
        ItemView.SoldOut => "When something sells out, it shows here.",
        _ => "Add what you sell with the + below.",
    };

    private void Show(ItemView view) { _view = view; _needsLook = false; }
    private void ClearFilters() { _search = ""; _category = null; _needsLook = false; _view = ItemView.All; }

    private void ToggleNeedsLook()
    {
        _needsLook = !NeedsLookOn;
        if (_needsLook) { _view = ItemView.All; _search = ""; _category = null; }
    }

    private void PickCategory(string? category) { _category = category; _sheet = ListSheet.None; }

    // ── Reading ──────────────────────────────────────────────────────────────────────────────────────────────
    protected override async Task OnInitializedAsync()
    {
        Host.ScreenActionRequested += AddRequested;
        Host.BackRequested += BackRequested;
        // As last read, at once (designer, 7 December 2026); then read again.
        if (Connected && Store.Kept() is { } kept) { _items = [.. kept.Items]; _categories = [.. kept.Categories]; }
        await ReadAsync();
        await FindNewPostsAsync();
    }

    private async Task ReadAsync()
    {
        if (!Connected) return;
        try
        {
            // Items and categories side by side.
            var itemsRead = Store.ListAsync(_life.Token);
            var categoriesRead = Store.ListCategoriesAsync(_life.Token);
            var items = await itemsRead;
            var categories = await categoriesRead;
            if (_disposed) return;
            _items = [.. items]; _categories = [.. categories]; _error = null;
            if (_category is not null && !_categories.Contains(_category, StringComparer.CurrentCultureIgnoreCase)) _category = null;
            WatchAgent();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException or System.Text.Json.JsonException)
        {
            if (!_disposed) _error = _items is null ? "Your items couldn't be loaded. Check your connection and try again." : "The list couldn't be refreshed. Check your connection and try again.";
        }
    }

    // While the agent is catching up on a save, the list reads its report again now and then, so "Updating your
    // agent…" goes by itself (as the web). Only the agent's part of each item is taken.
    private CancellationTokenSource? _watch;
    private void WatchAgent()
    {
        if (_watch is not null || !(_items ?? []).Any(item => item.Ai == AiProgress.Updating)) return;
        var watch = _watch = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        watch.CancelAfter(TimeSpan.FromMinutes(2));
        _ = WatchAsync(watch);
    }

    private async Task WatchAsync(CancellationTokenSource watch)
    {
        try
        {
            while ((_items ?? []).Any(item => item.Ai == AiProgress.Updating))
            {
                await Task.Delay(TimeSpan.FromSeconds(4), watch.Token);
                var fresh = (await Store.ListAsync(watch.Token)).ToDictionary(item => item.Id);
                foreach (var item in _items ?? []) if (fresh.TryGetValue(item.Id, out var latest)) AgentKnowledge.TakeReport(item, latest);
                if (!_disposed) await InvokeAsync(StateHasChanged);
            }
        }
        catch (Exception error) when (error is OperationCanceledException or HttpRequestException or InvalidOperationException or NotSupportedException) { }
        finally { if (ReferenceEquals(_watch, watch)) _watch = null; watch.Dispose(); }
    }

    // ── Availability, from the row (the web's quiet status menu) ─────────────────────────────────────────────
    private void OpenAvailability(CatalogEntry item)
    {
        _held = item;
        _stock = (item.Stock ?? 0).ToString(CultureInfo.InvariantCulture);
        _needStock = false; _sheetError = null;
        _sheet = ListSheet.Availability;
    }

    private static string ChoiceLabel(CatalogEntry item, ItemAvailability choice) =>
        choice == ItemAvailability.Hidden ? "Hidden" : ItemGuide.AvailabilityName(choice, item.Kind);

    private static string ChoiceText(CatalogEntry item, ItemAvailability choice) => choice switch
    {
        ItemAvailability.Available => item.Kind == CatalogKind.Service ? "Customers can book it" : "Customers can order it",
        ItemAvailability.SoldOut => item.Kind == CatalogKind.Service ? "Your agent says you're not booking it for now" : "Your agent says it's sold out for now",
        _ => "Not offered. Kept for later",
    };

    private static string DotClass(ItemAvailability choice) => choice switch
    {
        ItemAvailability.SoldOut => "is-out", ItemAvailability.Hidden => "is-hidden", _ => "is-available",
    };

    private async Task ChooseAsync(CatalogEntry item, ItemAvailability choice)
    {
        if (_saving.Contains(item.Id)) return;
        // Available with none counted: it needs a count first, so the sheet stays open to ask (as the web).
        if (choice == ItemAvailability.Available && ItemGuide.CountsStock(item) && (item.Stock ?? 0) <= 0)
        {
            _needStock = true; _stock = string.Empty;
            return;
        }
        if (choice == ItemGuide.Availability(item)) { CloseSheet(); return; }
        var changed = item.Copy();
        changed.IsHidden = choice == ItemAvailability.Hidden;
        if (choice != ItemAvailability.Hidden) changed.IsAvailable = choice == ItemAvailability.Available;
        await SaveAsync(changed, "We couldn't change availability. Check your connection and try again.");
    }

    private async Task SaveStockAsync(CatalogEntry item)
    {
        if (NumberText.Integer(_stock, 999999) is not { } count || _saving.Contains(item.Id)) return;
        var changed = item.Copy();
        changed.Stock = count;
        if (count > 0) { changed.IsAvailable = true; changed.IsHidden = false; }
        await SaveAsync(changed, "We couldn't save this count. Check your connection and try again.");
    }

    // Nothing on the list changes until the change is saved; a failure keeps the sheet open and says so.
    private async Task SaveAsync(CatalogEntry changed, string failed)
    {
        _saving.Add(changed.Id); _sheetError = null;
        try
        {
            await Store.SaveAsync(changed, _life.Token);
            _sheet = ListSheet.None;
            await ReadAsync();
            _held = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            if (!_disposed) _sheetError = failed;
        }
        finally { _saving.Remove(changed.Id); }
    }

    // ── Sheets, adding, back ─────────────────────────────────────────────────────────────────────────────────
    private string SheetTitle => _sheet switch
    {
        ListSheet.Availability => _held is { } held ? $"Can customers have {held.Name} now?" : "Availability",
        ListSheet.Category => "Categories",
        ListSheet.Add => "Add what you sell",
        ListSheet.Price => _held is { } priced ? $"New price for {priced.Name}" : "New price",
        ListSheet.MarkMany => $"Mark {PriceAdjustment.Plural(Chosen.Count)} as",
        ListSheet.MoveMany => $"Move {PriceAdjustment.Plural(Chosen.Count)} to",
        ListSheet.Prices => $"Change prices for {PriceAdjustment.Plural(Chosen.Count)}",
        ListSheet.Delete => _deleting.Count == 1 ? $"Delete {_deleting[0].Name}?" : $"Delete {PriceAdjustment.Plural(_deleting.Count)}?",
        ListSheet.Manage => "Manage categories",
        ListSheet.MoveTo => _moving is { } row ? $"Move {row.Original}'s items to" : "Move to",
        _ => "",
    };

    private void CloseSheet() { _sheet = ListSheet.None; _held = null; _sheetError = null; _adjust = null; _moving = null; }

    private void OpenAdd() => _sheet = ListSheet.Add;

    private void Start(string how) { _sheet = ListSheet.None; Nav.NavigateTo(MobileRoutes.NewProduct(how)); }

    private bool AddRequested()
    {
        if (!Connected) return false;
        _ = InvokeAsync(() => { _held = null; OpenAdd(); StateHasChanged(); });
        return true;
    }

    // Android's back closes the open sheet or menu, then stops choosing, before leaving the page.
    private bool BackRequested()
    {
        if (_sheet != ListSheet.None) { _ = InvokeAsync(() => { CloseSheet(); StateHasChanged(); }); return true; }
        if (_menu is not null) { _ = InvokeAsync(() => { _menu = null; StateHasChanged(); }); return true; }
        if (_selecting) { _ = InvokeAsync(() => { StopChoosing(); StateHasChanged(); }); return true; }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        Host.ScreenActionRequested -= AddRequested;
        Host.BackRequested -= BackRequested;
        Host.SetPageFooter(false); Host.SetActionInCard(MobileRoutes.Products, false);
        _life.Cancel();
        await ReleaseHoldAsync();
        _life.Dispose();
    }
}
