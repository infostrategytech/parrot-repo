using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Customers;
using Parrot.SharedComponents.Features.Tasks;
using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.Components.Features.Customers;

/// <summary>The phone's Customers list (designer, 23 November 2026): the web's directory, search, channel filter and
/// open tasks. A newer search replaces an older one, and the list stays on screen while it loads (the web's audit).</summary>
public partial class CustomersPage
{
    [Inject] private ICustomerDirectory Directory { get; set; } = default!;
    [Inject] private ITaskBoard Board { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private Parrot.Web.Features.Dashboard.Customers.ICustomerListReader Reader { get; set; } = default!;
    [Inject] private IPhoneContacts PhoneContacts { get; set; } = default!;

    private const int PageSize = 20;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _loading;
    private List<DirectoryCustomer>? _items;
    private IReadOnlyList<TaskBoardItem> _tasks = [];
    private int _total;
    private int? _nextSkip;
    private string _workspace = "", _search = "";
    private string? _channel, _error;
    private bool _refreshing, _loadingMore, _filtersOpen, _adding, _ways, _disposed;
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    private bool Filtering => _search.Trim().Length > 0 || _channel is not null;
    /// <summary>Nobody yet: the card holds Add customers, so the round + hides (designer, 16 December 2026).</summary>
    private bool NoCustomersYet => Directory.Available && _items is not null && _total == 0 && !Filtering;
    protected override void OnAfterRender(bool firstRender) => Host.SetActionInCard(MobileRoutes.Customers, NoCustomersYet && Directory.CanAdd);

    protected override async Task OnInitializedAsync()
    {
        _workspace = await ShellData.ReadWorkspaceIdAsync(_life.Token);
        Directory.Changed += Changed; Board.Changed += TasksChanged;
        Host.ScreenActionRequested += AddRequested; Host.BackRequested += BackRequested;
        if (!Directory.Available) return;
        await Task.WhenAll(LoadAsync(), LoadTasksAsync());
    }

    // The first page for the search and the channel, or as many as are showing when the list refreshes itself.
    private async Task LoadAsync(int delayMs = 0, bool keepLength = false)
    {
        if (!Directory.Available) return;
        _loading?.Cancel();
        _loading?.Dispose();
        var mine = _loading = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var token = mine.Token;
        _loadingMore = false;
        _refreshing = _items is not null;
        try
        {
            if (delayMs > 0) await Task.Delay(delayMs, token);
            StateHasChanged();
            var take = keepLength && _items is { Count: > PageSize } shown ? shown.Count : PageSize;
            var page = await Directory.ListAsync(_workspace, _search.Trim().Length > 0 ? _search.Trim() : null, _channel, 0, take, token);
            if (token.IsCancellationRequested) return;
            _items = [.. page.Items];
            _total = page.Total;
            _nextSkip = page.NextSkip;
            _now = DateTimeOffset.UtcNow;
            _error = null;
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        {
            if (token.IsCancellationRequested) return;
            _error = _items is null ? "Your customers couldn't be loaded." : "The list couldn't be refreshed. Check your connection and try again.";
        }
        finally { if (_loading == mine) _refreshing = false; }
        if (!_disposed) StateHasChanged();
    }

    private async Task LoadMoreAsync()
    {
        if (_nextSkip is not { } skip || _loadingMore || _refreshing || _items is null || _loading is not { } current) return;
        var token = current.Token;
        _loadingMore = true;
        try
        {
            var page = await Directory.ListAsync(_workspace, _search.Trim().Length > 0 ? _search.Trim() : null, _channel, skip, PageSize, token);
            if (token.IsCancellationRequested) return;
            _items.AddRange(page.Items.Where(item => _items.All(shown => shown.Id != item.Id)));
            _total = page.Total; _nextSkip = page.NextSkip; _error = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { if (!token.IsCancellationRequested) _error = "More customers couldn't be loaded. Try again."; }
        finally { if (_loading == current) _loadingMore = false; }
    }

    // Once they stop typing, not on every letter.
    private Task OnSearch(string? text) { _search = text ?? ""; return LoadAsync(300); }
    private Task PickChannelAsync(string? channel) { _channel = channel; return LoadAsync(); }
    private Task ClearAsync() { _search = ""; _channel = null; return LoadAsync(); }

    // ── What's open for each customer (when tasks can be kept) ──
    private async Task LoadTasksAsync()
    {
        if (!Board.Available) return;
        try { _tasks = await Board.ListAsync(_workspace, _life.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException) { _tasks = []; }
    }

    // Their conversations' tasks; someone without a conversation yet has the tasks added for them by name.
    private int OpenTasksFor(DirectoryCustomer customer)
    {
        var keys = customer.Channels.Select(channel => channel.Conversation).OfType<Parrot.SharedComponents.Features.Inbox.InboxConversationKey>().ToHashSet();
        return _tasks.Count(item => !TaskBoardWords.IsClosed(item.Task.Status) && item.Customer is { } who
            && (who.Conversation is { } key ? keys.Contains(key) : !Directory.ProfilesReadOnly && keys.Count == 0 && string.Equals(who.Name, customer.Name, StringComparison.CurrentCultureIgnoreCase)));
    }

    private void Open(DirectoryCustomer customer) => Nav.NavigateTo(MobileRoutes.CustomerPage(customer.Id));

    // ── Adding ──

    private async Task AddedAsync(DirectoryCustomer added)
    {
        _adding = false;
        _search = ""; _channel = null;
        await LoadAsync();
        Toasts.Show(new ToastMessage($"{added.Name} added.", ActionLabel: "View", OnAction: () => Open(added)));
    }

    // The round +: the ways to add customers.
    private bool AddRequested()
    {
        if (!Directory.CanAdd) return false;
        _ = InvokeAsync(() => { _filtersOpen = false; OpenAdd(); StateHasChanged(); });
        return true;
    }
    private void OpenAdd() { if (Directory.CanImport) _ways = true; else if (Directory.CanAdd) AddOne(); }
    private void AddOne() { _ways = false; _adding = true; }
    private void Import(string from) { if (Directory.CanImport) { _ways = false; Nav.NavigateTo(MobileRoutes.ImportCustomersFrom(from)); } }

    private async Task CheckCustomersAsync(string name)
    {
        _adding = false;
        _search = name; _channel = null;
        await LoadAsync();
    }

    // Add customer found them already: their page instead of a second of them.
    private void OpenExisting(DirectoryCustomer existing) { _adding = false; Open(existing); }

    // ── Live: someone added, or a customer who writes again, moves up ──
    private void Changed(string workspace)
    {
        if (_disposed || workspace != _workspace) return;
        _ = InvokeAsync(async () => { await LoadAsync(keepLength: true); await LoadTasksAsync(); StateHasChanged(); });
    }
    private void TasksChanged(string workspace)
    {
        if (_disposed || workspace != _workspace) return;
        _ = InvokeAsync(async () => { await LoadTasksAsync(); StateHasChanged(); });
    }

    // Android's back closes the filter before leaving the page. Add customer handles its own.
    private bool BackRequested()
    {
        if (_adding || !_filtersOpen && !_ways) return false;
        _ = InvokeAsync(() => { _filtersOpen = false; _ways = false; StateHasChanged(); });
        return true;
    }

    public void Dispose()
    {
        _disposed = true; Host.SetActionInCard(MobileRoutes.Customers, false);
        Directory.Changed -= Changed; Board.Changed -= TasksChanged;
        Host.ScreenActionRequested -= AddRequested; Host.BackRequested -= BackRequested;
        _loading?.Cancel(); _loading?.Dispose(); _life.Cancel(); _life.Dispose();
    }
}
