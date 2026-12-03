using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Customers;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;
using Parrot.SharedComponents.Services;

namespace Parrot.Mobile.Components.Features.Customers;

/// <summary>
/// A customer's own page (designer, 23 November 2026). Who they are comes from Customers; their tasks, notes, media and
/// the way out to their app come from their conversation, through the same boundaries the Inbox's customer sheet uses.
/// Someone without a conversation has their details and the tasks added for them by name.
/// </summary>
public partial class CustomerPage
{
    [Inject] private ICustomerDirectory Directory { get; set; } = default!;
    [Inject] private IInboxCustomerData CustomerData { get; set; } = default!;
    [Inject] private IInboxNotes Notes { get; set; } = default!;
    [Inject] private IInboxMediaData MediaData { get; set; } = default!;
    [Inject] private IInboxAttachmentDevice Device { get; set; } = default!;
    [Inject] private IInboxPlatformNavigation PlatformNavigation { get; set; } = default!;
    [Inject] private ITaskBoard Board { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "id")] public string? CustomerId { get; set; }

    private enum PageSheet { None, Tasks, Notes, NewNote, Media }
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _read;
    private string _workspace = "", _noteText = "";
    private string? _for, _error, _detailsError, _notesError, _mediaError, _noteError, _mediaBefore;
    private DirectoryCustomer? _customer;
    private InboxCustomerDetails? _details;
    private readonly List<InboxNote> _notes = [];
    private readonly List<InboxCustomerMedia> _media = [];
    private bool _missing, _detailsLoading, _notesLoading, _mediaLoading, _addingNote, _noteFromList, _creatingTask, _exporting, _disposed;
    private PageSheet _sheet;
    private MediaViewerItem? _viewer;
    private InboxMediaAttachment? _viewing;
    private IJSObjectReference? _module;

    /// <summary>Their conversation where they wrote last, if they've written.</summary>
    private InboxConversationKey? Key => _customer?.Primary?.Conversation;

    private string? AddedBy => _customer is { AddedByHand: true } added ? $"Added by You, {added.AddedAt.ToLocalTime():d MMM yyyy}" : null;

    private string SheetTitle => _sheet switch
    {
        PageSheet.Tasks => "Customer tasks", PageSheet.Notes => "Internal notes", PageSheet.NewNote => "Add internal note", PageSheet.Media => "Media & files", _ => "Customer details"
    };

    protected override async Task OnInitializedAsync()
    {
        _workspace = await ShellData.ReadWorkspaceIdAsync(_life.Token);
        Directory.Changed += Changed; Board.Changed += Changed; Host.BackRequested += BackRequested;
    }

    protected override async Task OnParametersSetAsync()
    {
        if (CustomerId == _for) return;
        // A different customer: nothing of the last one carries over.
        _read?.Cancel();
        _for = CustomerId; _customer = null; _details = null; _missing = false; _error = null; _sheet = PageSheet.None;
        _notes.Clear(); _media.Clear(); _mediaBefore = null; _noteText = "";
        _detailsLoading = _notesLoading = _mediaLoading = _creatingTask = false;
        _detailsError = _notesError = _mediaError = null;
        _viewer = null; _viewing = null;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (!Directory.Available) return;
        if (CustomerId is null) { _missing = true; return; }
        _read?.Cancel();
        _read?.Dispose();
        var mine = _read = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var token = mine.Token;
        _error = null;
        try
        {
            var customer = await Directory.ReadAsync(_workspace, CustomerId, token);
            if (token.IsCancellationRequested) return;
            _customer = customer;
            _missing = customer is null;
            _details = customer is null ? null : new InboxCustomerDetails(customer.Email, customer.Phone, null, [], [], CanCreateTask: false)
            { TasksAvailable = false };
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { if (!token.IsCancellationRequested) _error = "This customer couldn't be loaded."; return; }
        StateHasChanged();
        if (_customer is null) return;
        await Task.WhenAll(LoadDetailsAsync(), LoadNotesAsync(), LoadMediaAsync(true));
    }

    // From their conversation (as the Inbox's sheet), with what Customers knows added; without one, Customers' details
    // and the tasks added for them by name.
    private async Task LoadDetailsAsync()
    {
        if (_customer is not { } customer) return;
        var token = _read?.Token ?? _life.Token;
        _detailsLoading = true; _detailsError = null;
        try
        {
            if (Key is { } key)
            {
                var details = await CustomerData.ReadAsync(_workspace, key, token);
                if (!StillShowing(customer, token)) return;
                _details = Directory.ProfilesReadOnly
                    ? details with { Email = customer.Email, Phone = customer.Phone, CanCreateTask = false }
                    : details with { Email = details.Email ?? customer.Email, Phone = details.Phone ?? customer.Phone };
            }
            else if (!Directory.ProfilesReadOnly)
            {
                var tasks = Board.Available ? await Board.ListAsync(_workspace, token) : [];
                if (!StillShowing(customer, token)) return;
                var theirs = tasks.Where(item => item.Customer is { Conversation: null } who && string.Equals(who.Name, customer.Name, StringComparison.CurrentCultureIgnoreCase)
                    && !TaskBoardWords.IsClosed(item.Task.Status)).Select(item => item.Task).ToArray();
                _details = new InboxCustomerDetails(customer.Email, customer.Phone, null, theirs, [], CanCreateTask: Board.Available);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { if (StillShowing(customer, token)) _detailsError = "Some of their details couldn't load. Try again."; }
        finally { if (StillShowing(customer, token)) { _detailsLoading = false; StateHasChanged(); } }
    }

    private bool StillShowing(DirectoryCustomer customer, CancellationToken token) => !_disposed && !token.IsCancellationRequested && ReferenceEquals(_customer, customer);

    private async Task LoadNotesAsync()
    {
        if (_customer is not { } customer || Key is not { } key) return;
        var token = _read?.Token ?? _life.Token;
        _notesLoading = true; _notesError = null;
        try
        {
            var notes = await Notes.ListAsync(_workspace, key, token);
            if (StillShowing(customer, token)) { _notes.Clear(); _notes.AddRange(notes); }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException) { if (StillShowing(customer, token)) _notesError = "Notes couldn't load. Try again."; }
        finally { if (StillShowing(customer, token)) { _notesLoading = false; StateHasChanged(); } }
    }

    private async Task LoadMediaAsync(bool reset)
    {
        if (_customer is not { } customer || Key is not { } key || _mediaLoading) return;
        var token = _read?.Token ?? _life.Token;
        _mediaLoading = true; _mediaError = null;
        try
        {
            var page = await CustomerData.MediaAsync(_workspace, key, reset ? null : _mediaBefore, token);
            if (!StillShowing(customer, token)) return;
            if (reset) _media.Clear();
            foreach (var item in page.Items)
                if (!_media.Any(shown => shown.Message.Id == item.Message.Id && shown.File.Id == item.File.Id)) _media.Add(item);
            _mediaBefore = page.NextBefore;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException) { if (StillShowing(customer, token)) _mediaError = "Shared media couldn't load. Try again."; }
        finally { if (StillShowing(customer, token)) { _mediaLoading = false; StateHasChanged(); } }
    }

    private void Show(PageSheet sheet) { _noteFromList = false; _noteError = null; _sheet = sheet; }
    private void CloseSheet() { if (_addingNote) return; _sheet = PageSheet.None; }

    private void OpenTask(InboxCustomerTask task) { _sheet = PageSheet.None; Nav.NavigateTo(MobileRoutes.TaskPage(task.Id)); }

    private void OpenConversation(DirectoryChannel place)
    {
        if (place.Conversation is { } key) Nav.NavigateTo(MobileRoutes.Thread(key.ConnectionId, key.Sender));
    }

    private static TaskCustomerRef TaskCustomer(DirectoryCustomer customer) => new(customer.Name, customer.Primary?.Platform ?? customer.Platforms.FirstOrDefault() ?? "",
        customer.Primary is null ? customer.Phone ?? customer.Handle : null, customer.Primary?.Conversation);

    private async Task TaskAddedAsync(TaskBoardItem saved)
    {
        _creatingTask = false;
        await LoadDetailsAsync();
    }

    private async Task AddNoteAsync()
    {
        var text = _noteText.Trim();
        if (Directory.ProfilesReadOnly || !Notes.CanAddNote || Key is not { } key || _addingNote || text.Length == 0 || text.Length > InboxNote.MaxLength) return;
        _addingNote = true; _noteError = null;
        try
        {
            var note = await Notes.AddAsync(_workspace, key, text, null, _life.Token);
            _notes.Add(note); _noteText = "";
            _sheet = _noteFromList ? PageSheet.Notes : PageSheet.None;
            Toasts.Show("Note added for your team", ToastStatus.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException) { _noteError = "Your note couldn't be added. Try again."; }
        finally { _addingNote = false; }
    }

    // A photo opens in the viewer; any other file is saved to the phone (as in the conversation).
    private async Task OpenMediaAsync(InboxCustomerMedia item)
    {
        _sheet = PageSheet.None;
        if (!item.File.IsImage) { await ExportAsync(item.File); return; }
        if (!item.File.CanPreview || _customer is null) return;
        var sender = item.Message.Outgoing ? item.Message.Author ?? "You" : _customer.Name;
        _viewing = item.File;
        _viewer = new(item.File.Url!, item.File.Name, sender, item.Message.Outgoing ? "own-message" : _customer.Seed, Initials.From(sender), item.Message.ReceivedAt.ToLocalTime().ToString("d MMM, h:mm tt"));
    }
    private Task SaveViewedAsync() => _viewing is { } file ? ExportAsync(file) : Task.CompletedTask;
    private async Task ExportAsync(InboxMediaAttachment file)
    {
        if (Key is not { } key || _exporting) return;
        _exporting = true;
        try { var content = await MediaData.DownloadAsync(_workspace, key, file.Id, _life.Token); await Device.ExportAsync(content, _life.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException or JSException)
        { Toasts.ShowError("This file couldn't be opened. Try again."); }
        finally { _exporting = false; }
    }

    private async Task CopyAsync(string value)
    {
        try
        {
            _module ??= await JS.InvokeAsync<IJSObjectReference>("import", _life.Token, "./_content/Parrot.SharedComponents/js/mobile-inbox.js");
            if (!await _module.InvokeAsync<bool>("copyText", value)) Toasts.Show("Couldn't copy. Try again.", ToastStatus.Info);
            // Android 13 and later show their own preview of what was copied.
            else if (!await _module.InvokeAsync<bool>("systemConfirmsCopy")) Toasts.Show("Copied", ToastStatus.Info);
        }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException) { }
    }

    private async Task OpenPlatformAsync()
    {
        if (_details?.PlatformLink is not { IsSafe: true } link) return;
        try { if (!await PlatformNavigation.OpenAsync(link, _life.Token)) Toasts.ShowError($"Couldn't open {link.Platform}. Try again."); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or JSException)
        { Toasts.ShowError($"Couldn't open {link.Platform}. An app or browser may not be available."); }
    }

    // A task added or changed elsewhere, or their details changed: read them again.
    private void Changed(string workspace)
    {
        if (_disposed || workspace != _workspace || _customer is null) return;
        _ = InvokeAsync(LoadDetailsAsync);
    }

    // Android's back closes what's open before leaving the page. The task editor handles its own.
    private bool BackRequested()
    {
        if (_creatingTask) return false;
        if (_viewer is not null) { _ = InvokeAsync(() => { _viewer = null; _viewing = null; StateHasChanged(); }); return true; }
        if (_sheet == PageSheet.None) return false;
        _ = InvokeAsync(() => { if (_sheet == PageSheet.NewNote && _noteFromList) _sheet = PageSheet.Notes; else CloseSheet(); StateHasChanged(); });
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        Directory.Changed -= Changed; Board.Changed -= Changed; Host.BackRequested -= BackRequested;
        _read?.Cancel(); _read?.Dispose(); _life.Cancel();
        _ = _module?.DisposeAsync().AsTask().ContinueWith(_ => { }, TaskScheduler.Default);
        _life.Dispose();
    }
}
