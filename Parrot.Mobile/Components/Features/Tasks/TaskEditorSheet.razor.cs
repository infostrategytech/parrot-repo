using System.Globalization;
using Microsoft.AspNetCore.Components;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Services;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

namespace Parrot.Mobile.Components.Features.Tasks;

/// <summary>New task and Edit task on the phone (designer, 19 November 2026), the web's NewTaskDialog in one sheet.</summary>
public partial class TaskEditorSheet
{
    [Inject] private ITaskBoard Board { get; set; } = default!;
    [Inject] private IInboxCustomerTasks CustomerTasks { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;

    [Parameter] public bool Open { get; set; }
    /// <summary>Opened from a conversation: the task is for this customer, and that isn't changed here.</summary>
    [Parameter] public TaskCustomerRef? Customer { get; set; }
    /// <summary>Editing this task, rather than adding one.</summary>
    [Parameter] public TaskBoardItem? Editing { get; set; }
    [Parameter] public EventCallback OnClose { get; set; }
    [Parameter] public EventCallback<TaskBoardItem> OnSaved { get; set; }

    private enum EditorView { Form, Kind, Customer, Due, Catalog, Assign, Discard }

    private sealed class ItemRow
    {
        public string UiId { get; } = "task-item-" + Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "";
        public string Quantity { get; set; } = "1";
        public string Price { get; set; } = "";
        public string? Note { get; set; }
        public bool Charge { get; set; }
    }

    private readonly CancellationTokenSource _life = new();
    private EditorView _view;
    private bool _wasOpen, _kindPicked, _walkIn, _urgent, _tried, _saving, _loadProblem, _customersLoading, _disposed, _subscribed, _showCustomer, _showItems;
    private string _workspace = "", _viewer = "", _text = "", _kind = "Other", _walkName = "", _walkPhone = "", _address = "", _amount = "", _customerSearch = "", _catalogSearch = "";
    private string? _error, _assigneeId, _initial;
    private TaskCustomerRef? _customer;
    private List<ItemRow> _items = [];
    private DateOnly? _dueDay;
    private TimeOnly? _dueTime;
    private Guid _request;
    private IReadOnlyList<InboxTaskPerson> _team = [];
    private IReadOnlyList<TaskCustomerRef> _customers = [];
    private IReadOnlyList<TaskCatalogItem> _catalog = [];
    private IReadOnlyList<TaskBoardItem> _open = [];

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
    private string Currency => CurrencyAmount.Code(Editing?.Task.CurrencyCode ?? _catalog.FirstOrDefault()?.CurrencyCode);
    private string Symbol => CurrencyAmount.Symbol(Currency);
    private bool HasText => _text.Trim().Length > 0;
    private InboxTaskPerson? Assignee => _team.FirstOrDefault(person => person.Id == _assigneeId);
    private static string? NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static string NameOr(ItemRow row, string fallback) => row.Name.Trim().Length > 0 ? row.Name.Trim() : fallback;

    private string SheetTitle => _view switch
    {
        EditorView.Kind => "Type",
        EditorView.Customer => "Who it's for",
        EditorView.Due => "Due",
        EditorView.Catalog => "From Products",
        EditorView.Assign => "Who's on it",
        EditorView.Discard => Editing is null ? "Discard this task?" : "Discard your changes?",
        _ => Editing is null ? "New task" : "Edit task",
    };

    // ── Opening: from the task being edited, or empty ────────────────────────────────────────────────────────
    protected override async Task OnParametersSetAsync()
    {
        if (!_subscribed) { Host.BackRequested += BackRequested; _subscribed = true; }
        if (Open && !_wasOpen)
        {
            _wasOpen = true;
            Reset();
            var context = await ShellData.ReadAsync(_life.Token); _workspace = context.WorkspaceId; _viewer = context.UserId;
            if (Editing is { } task) Fill(task);
            _initial = Stamp();
            // A new task starts with the caret in its sentence, so the keyboard comes up with the sheet (Pixel review).
            _focusSentence = Editing is null;
            await LoadAsync();
        }
        _wasOpen = Open;
    }

    // What helps fill it in; without it the task can still be added (no one to assign, a customer typed in).
    private async Task LoadAsync()
    {
        _customersLoading = Customer is null;
        try { _team = await CustomerTasks.TeamAsync(_workspace, _life.Token); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { _team = []; _loadProblem = true; }
        catch (OperationCanceledException) { return; }
        try { _open = (await Board.ListAsync(_workspace, _life.Token)).Where(item => !TaskBoardWords.IsClosed(item.Task.Status)).ToArray(); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { _open = []; }
        catch (OperationCanceledException) { return; }
        try { if (Customer is null) _customers = await Board.CustomersAsync(_workspace, _life.Token); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { _customers = []; _loadProblem = true; }
        catch (OperationCanceledException) { return; }
        finally { _customersLoading = false; }
        try { _catalog = await Board.ItemsAsync(_workspace, _life.Token); }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException) { _catalog = []; }
        catch (OperationCanceledException) { }
    }

    private TextArea? _sentence;
    private bool _focusSentence;
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!_focusSentence || _sentence is null || _view != EditorView.Form) return;
        _focusSentence = false;
        await Task.Delay(320);
        try { if (!_disposed && _sentence is not null) await _sentence.FocusAsync(); }
        catch (Exception error) when (error is Microsoft.JSInterop.JSException or Microsoft.JSInterop.JSDisconnectedException or TaskCanceledException) { }
    }

    private void Reset()
    {
        _view = EditorView.Form;
        _text = _walkName = _walkPhone = _address = _amount = _customerSearch = _catalogSearch = "";
        _kind = "Other";
        _kindPicked = _walkIn = _urgent = _tried = _saving = _loadProblem = _showCustomer = _showItems = false;
        _error = null; _assigneeId = null; _customer = null; _items = []; _dueDay = null; _dueTime = null;
        _request = Guid.NewGuid();
    }

    // Editing: everything a person can enter, as it is now.
    private void Fill(TaskBoardItem item)
    {
        var task = item.Task;
        _text = TaskBoardWords.Join(task.Title, task.Description);
        _kind = task.Kind; _kindPicked = true;
        if (item.Customer is { } customer)
        {
            if (customer.Conversation is null) { _walkIn = true; _walkName = customer.Name; _walkPhone = customer.Contact ?? ""; }
            else _customer = customer;
        }
        _address = task.Address ?? "";
        _items = task.Lines.Select(line => new ItemRow
        {
            Name = line.Name, Quantity = line.Quantity.ToString(CultureInfo.InvariantCulture),
            Price = line.Price?.ToString("0.##", CultureInfo.InvariantCulture) ?? "", Note = line.Note, Charge = line.Charge,
        }).ToList();
        if (task.Lines.All(line => line.Price is null) && task.Total is { } total) _amount = total.ToString("0.##", CultureInfo.InvariantCulture);
        _showCustomer = item.Customer is not null || _address.Length > 0;
        _showItems = _items.Count > 0 || _amount.Length > 0;
    }

    // ── The form ───────────────────────────────────────────────────────────────────────────────────────────
    private void OnText(string? value)
    {
        _text = value ?? "";
        // The type follows the words until the person picks one.
        if (!_kindPicked) _kind = TaskBoardWords.Guess(_text);
    }
    private void Go(EditorView view) { if (!_saving) { _error = null; _view = view; } }
    // Every view returns to the form, where the items are too.
    private void Back() => _view = EditorView.Form;
    private void PickKind(string kind) { _kind = kind; _kindPicked = true; _view = EditorView.Form; }

    private TaskCustomerRef? ChosenCustomer => Customer ?? (_walkIn
        ? (_walkName.Trim().Length > 0 ? new TaskCustomerRef(_walkName.Trim(), "", _walkPhone.Trim().Length > 0 ? _walkPhone.Trim() : null) : null)
        : _customer);
    private IEnumerable<TaskCustomerRef> MatchingCustomers => _customers.Where(person => _customerSearch.Trim().Length == 0
        || person.Name.Contains(_customerSearch.Trim(), StringComparison.CurrentCultureIgnoreCase));
    private void PickCustomer(TaskCustomerRef customer) { _customer = customer; _walkIn = false; _view = EditorView.Form; }
    private void PickWalkIn() { _customer = null; _walkIn = true; }
    private void RemoveCustomer() { _customer = null; _walkIn = false; _walkName = _walkPhone = ""; _view = EditorView.Form; }
    // "+ Customer" adds its part of the form and opens the list to pick from; from a chat, it's "+ Address".
    private void AddCustomer() { if (_saving) return; _showCustomer = true; if (Customer is null) Go(EditorView.Customer); }
    private void RemoveCustomerSection() { RemoveCustomer(); _address = ""; _showCustomer = false; }
    private string? CustomerValue => ChosenCustomer is { } who
        ? (who.Conversation is not null && TaskBoardWords.Channel(who.Channel) is { Length: > 0 } channel ? $"{who.Name} · {channel}" : who.Name)
        : _walkIn ? "Someone not in your Inbox" : null;
    // A walk-in's number, checked as every screen checks one: only when given, once Add task is pressed.
    private string? WalkPhoneAdvice => _tried && _walkIn ? ContactText.Phone(_walkPhone).Advice : null;

    // Another open task for the same customer: said, never blocked.
    private TaskBoardItem? Duplicate => ChosenCustomer?.Conversation is { } key
        ? _open.FirstOrDefault(item => item.Customer?.Conversation == key && item.Task.Id != Editing?.Task.Id) : null;

    private string? DueValue => _dueDay is null ? null : TaskBoardWords.Due(_dueDay, _dueTime, DateTime.Now).Text;
    // "No date" takes the time off with the day.
    private void PickDueDay(DateOnly? day) { _dueDay = day; if (day is null) _dueTime = null; }

    private void ShowItems() { if (_saving) return; _showItems = true; if (_items.Count == 0) _items.Add(new ItemRow()); }
    private void RemoveItems() { _items.Clear(); _amount = ""; _showItems = false; }
    private IEnumerable<TaskCatalogItem> MatchingCatalog => _catalog.Where(item => CurrencyAmount.Code(item.CurrencyCode) == Currency
        && (_catalogSearch.Trim().Length == 0 || item.Name.Contains(_catalogSearch.Trim(), StringComparison.CurrentCultureIgnoreCase)));
    private void AddFromCatalog(TaskCatalogItem entry)
    {
        var empty = _items.FirstOrDefault(row => !row.Charge && row.Name.Trim().Length == 0);
        var row = empty ?? new ItemRow();
        row.Name = entry.Name;
        row.Price = entry.Price?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
        if (empty is null) _items.Add(row);
        _catalogSearch = ""; _view = EditorView.Form;
    }

    /// <summary>An amount typed loosely: "17,500", "₦17500" and "17500" are the same.</summary>
    private decimal? Money(string text)
    {
        var clean = text.Trim();
        if (Symbol.Length > 0 && clean.StartsWith(Symbol, StringComparison.Ordinal)) clean = clean[Symbol.Length..].Trim();
        return NumberText.Decimal(clean);
    }
    // Items first, then charges, each as typed; an empty row is left out.
    private IReadOnlyList<InboxTaskLine> Lines => _items.OrderBy(row => row.Charge).Where(row => row.Name.Trim().Length > 0)
        .Select(row => new InboxTaskLine(row.Name.Trim(), !row.Charge && int.TryParse(row.Quantity, out var quantity) && quantity > 0 ? quantity : 1, Money(row.Price), row.Note, row.Charge))
        .ToArray();
    private decimal? LinesTotal => Lines.Any(line => line.Price is not null) ? Lines.Sum(line => (line.Price ?? 0) * line.Quantity) : null;

    private bool Valid => HasText
        && (!_walkIn || _walkName.Trim().Length > 0)
        && (!_walkIn || ContactText.Phone(_walkPhone).Problem is null)
        && _items.All(row => row.Price.Length == 0 || Money(row.Price) is not null)
        && (_amount.Length == 0 || Money(_amount) is not null);

    // ── Saving ─────────────────────────────────────────────────────────────────────────────────────────────
    private async Task SaveAsync()
    {
        if (_saving || !Open) return;
        _tried = true; _error = null;
        if (!Valid)
        {
            // Back to where the problem is, so it's seen (the items are on the form).
            _view = !HasText ? EditorView.Form
                : _walkIn && (_walkName.Trim().Length == 0 || ContactText.Phone(_walkPhone).Problem is not null) ? EditorView.Customer
                : EditorView.Form;
            return;
        }
        var (title, rest) = TaskBoardWords.Split(_text);
        var draft = new TaskDraft(_kind, title, rest, ChosenCustomer, NullIfEmpty(_address), Lines, LinesTotal ?? Money(_amount),
            _urgent, _dueDay, _dueDay is null ? null : _dueTime, _assigneeId, Lines.Count > 0 || _amount.Length > 0 ? Currency : null);
        if (draft.Validate() is { } invalid) { _error = invalid; return; }
        _saving = true;
        try
        {
            TaskBoardItem saved;
            if (Editing is { } item)
            {
                saved = await Board.EditAsync(_workspace, item.Task.Id, item.Task.Revision, draft, _life.Token);
                Toasts.Show("Changes saved.");
            }
            else
            {
                saved = await Board.CreateAsync(_workspace, _request, draft, _life.Token);
                Toasts.Show("Task added.");
            }
            if (_disposed) return;
            _initial = null; _saving = false;
            await OnSaved.InvokeAsync(saved);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException or NotSupportedException)
        {
            if (_disposed) return;
            // A changed task can't be saved over; anything else keeps the details here to try again.
            _error = error is TaskWriteUnconfirmedException ? error.Message
                : error is InvalidOperationException { Message: var message } && (message.StartsWith("Someone changed", StringComparison.Ordinal)
                    || message.StartsWith("Saving this currency", StringComparison.Ordinal)) ? message
                : Editing is null ? "Couldn't add the task. Your details are still here. Try again." : "Couldn't save the changes. Try again.";
            if (Editing is null && error is not TaskWriteUnconfirmedException) _request = Guid.NewGuid();
        }
        finally { _saving = false; }
    }

    // ── Leaving ────────────────────────────────────────────────────────────────────────────────────────────
    private string Stamp() => System.Text.Json.JsonSerializer.Serialize(new
    {
        Text = _text.Trim(), Kind = _kind, Customer = ChosenCustomer, Address = _address.Trim(),
        Items = _items.Where(row => row.Name.Trim().Length > 0 || row.Price.Length > 0 || row.Quantity != "1").Select(row => new { row.Name, row.Quantity, row.Price, row.Charge }).ToArray(),
        Amount = _amount.Trim(), _dueDay, _dueTime, _assigneeId, _urgent,
    });
    private Task CloseAsync()
    {
        if (_saving) return Task.CompletedTask;
        if (_view == EditorView.Discard) { _view = EditorView.Form; return Task.CompletedTask; }
        if (_initial is not null && _initial != Stamp()) { _view = EditorView.Discard; return Task.CompletedTask; }
        return OnClose.InvokeAsync();
    }
    private Task DiscardAsync() { _initial = null; return OnClose.InvokeAsync(); }

    // Android's back steps back inside the sheet, then asks before closing it.
    private bool BackRequested()
    {
        if (!Open) return false;
        _ = InvokeAsync(async () =>
        {
            if (_view is EditorView.Form or EditorView.Discard) await CloseAsync(); else Back();
            StateHasChanged();
        });
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        if (_subscribed) Host.BackRequested -= BackRequested;
        _life.Cancel(); _life.Dispose();
    }
}
