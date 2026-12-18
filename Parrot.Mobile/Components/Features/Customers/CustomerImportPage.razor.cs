using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Customers;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Services;
using Parrot.Web.Features.Dashboard.Customers;

namespace Parrot.Mobile.Components.Features.Customers;

/// <summary>
/// Importing customers on the phone (designer, 23 November 2026). Everything is read on the phone with the web's
/// CustomerImport (spreadsheets, contacts files, pasted lists, numbers, the checks) except a photo, which needs the
/// reading service (ICustomerListReader; demo only today). The ready rows are added one by one through the customers
/// directory, as the web does through the customers API. An unconfirmed save pauses the import.
/// </summary>
public partial class CustomerImportPage
{
    [Inject] private ICustomerDirectory Directory { get; set; } = default!;
    [Inject] private ICustomerListReader Reader { get; set; } = default!;
    [Inject] private IPhoneContacts PhoneContacts { get; set; } = default!;
    [Inject] private ICustomerFilePicker FilePicker { get; set; } = default!;
    [Inject] private IInboxAttachmentDevice PhotoDevice { get; set; } = default!;
    [Inject] private IMobileShellData ShellData { get; set; } = default!;
    [Inject] private AuroraInterop Interop { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "from")] public string? From { get; set; }

    private enum Stage { Photo, File, Paste, Contacts, Reading, Review, Adding, Done }
    private enum Source { Photo, File, Paste, Contacts }
    private enum ImportSheet { None, Edit, Leave }

    // Past this many ready rows, the rest wait behind "Show all" (as the web).
    private const int ReadyShown = 20;
    private const string HardToRead = "Hard to read: check the number";

    private readonly CancellationTokenSource _life = new();
    private Stage _stage = Stage.Paste;
    private Source _source;
    private ImportSheet _sheet;
    private string _workspace = "", _pasted = "", _contactSearch = "";
    private string? _error, _fileName, _leaveTo, _for;
    private bool _camera, _clickPending, _showAllReady, _allowLeave, _contactsLoading, _contactsDenied, _disposed;
    private int _fileKey;
    private InputFile? _input;

    private IReadOnlyList<PhoneContact>? _contacts;
    private readonly HashSet<string> _chosenContacts = [];

    private List<ImportDraft> _drafts = [];
    private Dictionary<int, List<string>> _problems = [];
    // Which group each row shows in, decided when the list is read and each time a row is done with, so a row being
    // corrected doesn't jump away mid-edit (as the web).
    private HashSet<int> _lookIds = [];
    private int? _editing;
    private IReadOnlySet<string> _knownPhones = new HashSet<string>();
    private IReadOnlySet<string> _knownEmails = new HashSet<string>();
    private List<ImportDraft> _queue = [];
    private int _done, _added;
    private IReadOnlyList<CustomerImportResult> _results = [];
    private bool ImportPaused => _results.Any(result => result.Outcome is CustomerImportOutcome.Paused or CustomerImportOutcome.Unconfirmed);
    private int ExistingCount => _results.Count(result => result.Outcome == CustomerImportOutcome.AlreadyExists);
    private int NotAddedCount => _drafts.Count - _queue.Count + _results.Count(result => result.Outcome == CustomerImportOutcome.Rejected);
    private int RemainingCount => _results.Count(result => result.Outcome == CustomerImportOutcome.NotAttempted);
    private IEnumerable<CustomerImportResult> RowIssues => _results.Where(result => result.Message is not null);

    private List<ImportDraft> NeedLook => _drafts.Where(draft => _lookIds.Contains(draft.Id)).ToList();
    private List<ImportDraft> ReadyRows => _drafts.Where(draft => !_lookIds.Contains(draft.Id)).ToList();
    // What's added: every row with nothing to fix now, wherever it shows.
    private List<ImportDraft> Ready => _drafts.Where(draft => ProblemsOf(draft).Count == 0).ToList();
    private ImportDraft? Editing => _drafts.FirstOrDefault(draft => draft.Id == _editing);
    private List<string> ProblemsOf(ImportDraft draft) => _problems.TryGetValue(draft.Id, out var list) ? list : [];

    private string FoundLine => _drafts.Count == 1 ? "1 customer found." : $"{_drafts.Count} customers found.";
    private string SourceLine => _source switch
    {
        Source.Photo => "From your photo.",
        Source.Contacts => "From your contacts.",
        Source.File => $"From {_fileName}.",
        _ => "From what you pasted.",
    };

    private static string DraftName(ImportDraft draft) => draft.Name.Trim().Length > 0 ? draft.Name.Trim() : "No name";
    private static string Details(ImportDraft draft) => string.Join(" · ", new[]
    {
        draft.Number is { } number ? CustomerImport.Display(number) : draft.Phone.Trim().Length > 0 ? draft.Phone.Trim() : null,
        draft.Email.Trim().Length > 0 ? draft.Email.Trim() : null,
    }.Where(part => part is not null));
    private static string? PhoneHelp(ImportDraft draft) => CustomerImport.Phone(draft.Phone) switch
    {
        { Local: true, Number: { } saved } => $"Saved as {CustomerImport.Display(saved)}.",
        { Problem: not null } reading => reading.Advice ?? reading.Problem,
        _ => null,
    };

    private string SheetTitle => _sheet switch { ImportSheet.Edit => "Check this customer", ImportSheet.Leave => "Leave this import?", _ => "" };

    protected override async Task OnInitializedAsync()
    {
        if (!Directory.CanImport) return;
        _workspace = await ShellData.ReadWorkspaceIdAsync(_life.Token);
        Host.BackRequested += BackRequested;
    }

    protected override void OnParametersSet()
    {
        if (From == _for) return;
        _for = From;
        Reset();
        _stage = From switch
        {
            "photo" when Reader.CanReadPhotos => Stage.Photo,
            "contacts" when Directory.CanImportDeviceContacts && PhoneContacts.Available => Stage.Contacts,
            "file" => Stage.File,
            _ => Stage.Paste,
        };
    }

    private void Reset()
    {
        _error = _fileName = null;
        _pasted = _contactSearch = "";
        _contacts = null; _chosenContacts.Clear(); _contactsDenied = false;
        _drafts = []; _problems = []; _lookIds = []; _editing = null;
        _knownPhones = new HashSet<string>(); _knownEmails = new HashSet<string>();
        _queue = []; _results = []; _done = _added = 0; _showAllReady = false;
        _sheet = ImportSheet.None;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The browser preview's own file chooser, opened once its input is on the page.
        if (_clickPending && _input?.Element is { } element)
        {
            _clickPending = false;
            try { await Interop.ClickAsync(element); } catch (JSException) { }
        }
    }

    // ── A photo ──────────────────────────────────────────────────────────────────────────────────────────────
    private async Task PickPhotoAsync(InboxFileSource source)
    {
        _camera = source == InboxFileSource.Camera;
        _error = null;
        if (!PhotoDevice.UsesNativePicker) { _fileKey++; _clickPending = true; StateHasChanged(); return; }
        try
        {
            var photo = await PhotoDevice.PickAsync(source, _life.Token);
            if (photo is null) return;
            await ReadPhotoAsync(photo.Content.ToArray(), photo.ContentType);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        { _error = "That photo couldn't be opened. Try another."; }
    }

    private async Task ReadPhotoAsync(byte[] content, string contentType)
    {
        _source = Source.Photo;
        _stage = Stage.Reading;
        StateHasChanged();
        try
        {
            using var stream = new MemoryStream(content);
            var (entries, problem) = CustomerImport.Checked([.. await Reader.ReadPhotoAsync(stream, contentType, _life.Token)], "customers we could read in that photo");
            if (problem is not null)
            {
                _stage = Stage.Photo;
                _error = entries.Count == 0 ? "We couldn't find any customers in that photo. Try a clearer photo, flat and in good light, or paste the list." : problem;
                return;
            }
            await ReviewAsync(entries);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or InvalidOperationException or IOException)
        { _stage = Stage.Photo; _error = "That photo couldn't be read. Try again, or paste the list."; }
    }

    // ── A file ───────────────────────────────────────────────────────────────────────────────────────────────
    private async Task PickFileAsync()
    {
        _error = null;
        if (!FilePicker.Native) { _fileKey++; _clickPending = true; StateHasChanged(); return; }
        try
        {
            if (await FilePicker.PickAsync(_life.Token) is { } picked) await ReadFileAsync(picked.Name, picked.Content);
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException error) { _error = error.Message; }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        { _error = "That file couldn't be opened. Try another."; }
    }

    private async Task ReadFileAsync(string name, byte[] content)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (!CustomerImport.SheetExtensions.Contains(extension))
        {
            _error = "That kind of file can't be read. Choose a spreadsheet (Excel or CSV) or a contacts file (.vcf).";
            return;
        }
        _fileName = name;
        _source = Source.File;
        using var stream = new MemoryStream(content);
        var (entries, problem) = CustomerImport.ReadFile(stream, name);
        if (problem is not null) { _error = problem; return; }
        _stage = Stage.Reading;
        StateHasChanged();
        try { await ReviewAsync(entries); }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { _stage = Stage.File; _error = "The list couldn't be checked. Check your connection and try again."; }
    }

    // The browser preview: a photo or a file through the browser's own picker.
    private async Task BrowserFileAsync(InputFileChangeEventArgs args)
    {
        var file = args.File;
        try
        {
            if (_stage == Stage.Photo)
            {
                var shrunk = await file.RequestImageFileAsync("image/jpeg", 2000, 2000);
                await using var photo = shrunk.OpenReadStream(CustomerImport.MaxPhotoBytes, _life.Token);
                using var memory = new MemoryStream();
                await photo.CopyToAsync(memory, _life.Token);
                await ReadPhotoAsync(memory.ToArray(), "image/jpeg");
                return;
            }
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            var limit = extension == ".vcf" ? CustomerImport.MaxVcfBytes : extension == ".xlsx" ? CustomerImport.MaxSheetBytes : CustomerImport.MaxTextBytes;
            if (file.Size > limit) { _error = $"That file is bigger than {limit / (1024 * 1024)} MB. Split it and import it in parts."; return; }
            await using var stream = file.OpenReadStream(limit, _life.Token);
            using var copy = new MemoryStream();
            await stream.CopyToAsync(copy, _life.Token);
            await ReadFileAsync(file.Name, copy.ToArray());
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or JSException)
        { _error = "That file couldn't be read. Try another."; }
    }

    // ── Pasted ───────────────────────────────────────────────────────────────────────────────────────────────
    private async Task ReadPastedAsync()
    {
        _error = null;
        var (entries, problem) = CustomerImport.Checked(CustomerImport.ReadText(_pasted), "names or numbers in what you pasted");
        if (problem is not null) { _error = problem; return; }
        _source = Source.Paste;
        _stage = Stage.Reading;
        StateHasChanged();
        try { await ReviewAsync(entries); }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { _stage = Stage.Paste; _error = "The list couldn't be checked. Check your connection and try again."; }
    }

    // ── The phone's contacts ─────────────────────────────────────────────────────────────────────────────────
    private IEnumerable<PhoneContact> ShownContacts
    {
        get
        {
            var query = _contactSearch.Trim();
            var digits = new string(query.Where(char.IsAsciiDigit).ToArray());
            return (_contacts ?? []).Where(contact => query.Length == 0 || contact.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || digits.Length >= 3 && contact.Phones.Any(phone => new string(phone.Where(char.IsAsciiDigit).ToArray()).Contains(digits, StringComparison.Ordinal)));
        }
    }

    private static string ContactLine(PhoneContact contact) => contact.Phones.FirstOrDefault() is { } phone
        ? (CustomerImport.Phone(phone).Number is { } number ? CustomerImport.Display(number) : phone) + (contact.Phones.Count > 1 ? $" · {contact.Phones.Count - 1} more" : "")
        : contact.Emails.FirstOrDefault() ?? "";

    private async Task ReadContactsAsync()
    {
        _error = null;
        _contactsDenied = false;
        _contactsLoading = true;
        StateHasChanged();
        try
        {
            var result = await PhoneContacts.ReadAsync(_life.Token);
            if (result.Access == PhoneContactsAccess.Allowed) _contacts = result.Contacts;
            else _contactsDenied = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        { _error = "Your contacts couldn't be read. Try again, or import a contacts file instead."; }
        finally { _contactsLoading = false; }
    }

    private void ToggleContact(string id) { if (!_chosenContacts.Remove(id)) _chosenContacts.Add(id); }

    private Task OpenSettingsAsync() => PhoneContacts.OpenSettingsAsync();

    // Each chosen contact becomes a row: their first mobile number, and their first email. A number the checks can't
    // read stays as it was saved, so it's shown to be fixed rather than dropped.
    private async Task ReviewContactsAsync()
    {
        var chosen = (_contacts ?? []).Where(contact => _chosenContacts.Contains(contact.Id)).ToList();
        if (chosen.Count == 0) return;
        var entries = chosen.Select(contact => new ImportEntry(contact.Name,
            contact.Phones.FirstOrDefault(phone => CustomerImport.Phone(phone).Problem is null) ?? contact.Phones.FirstOrDefault(),
            contact.Emails.FirstOrDefault())).ToList();
        _source = Source.Contacts;
        _stage = Stage.Reading;
        StateHasChanged();
        try { await ReviewAsync(entries); }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { _stage = Stage.Contacts; _error = "The list couldn't be checked. Check your connection and try again."; }
    }

    // ── Reviewing ────────────────────────────────────────────────────────────────────────────────────────────
    private async Task ReviewAsync(IReadOnlyList<ImportEntry> entries)
    {
        if (Directory.ImportRowLimit is { } limit && entries.Count > limit)
        {
            _stage = _source == Source.File ? Stage.File : Stage.Paste;
            _error = $"Import up to {limit:N0} customers at a time. Split this list and try again.";
            return;
        }
        (_knownPhones, _knownEmails) = await CheckDuplicatesAsync(entries);
        _drafts = entries.Select((entry, index) => new ImportDraft(index + 1, entry)).ToList();
        _editing = null;
        _showAllReady = false;
        Recheck(regroup: true);
        _stage = Stage.Review;
    }

    private async Task<(IReadOnlySet<string> Phones, IReadOnlySet<string> Emails)> CheckDuplicatesAsync(IReadOnlyList<ImportEntry> entries)
    {
        List<string> phones = [.. entries
            .Select(e => CustomerImport.Phone(e.Phone ?? "").Number)
            .Where(n => n is not null)
            .Select(n => n!.TrimStart('+'))
            .Distinct()];
        List<string> emails = [.. entries
            .Select(e => e.Email?.Trim().ToLowerInvariant())
            .Where(e => !string.IsNullOrEmpty(e) && CustomerImport.IsEmail(e!))
            .Select(e => e!)
            .Distinct()];
        if (phones.Count == 0 && emails.Count == 0)
            return (new HashSet<string>(), new HashSet<string>());
        return await Directory.CheckImportDuplicatesAsync(_workspace, phones, emails, _life.Token);
    }

    private void Recheck(bool regroup = false)
    {
        _problems = ImportReview.Problems(_drafts, _knownPhones, _knownEmails);
        if (Directory.ImportRequiresContactDetails)
        {
            foreach (var draft in _drafts)
            {
                if (draft.Phone.Trim().Length == 0 && draft.Email.Trim().Length == 0)
                    _problems[draft.Id].Add("Add a phone number or email");
                if (draft.Name.Trim().Length is > 120 and <= 256) _problems[draft.Id].Add("Use a name of up to 120 characters");
                if (draft.Email.Trim().Length > 200) _problems[draft.Id].Add("Use an email of up to 200 characters");
            }
        }
        if (regroup) _lookIds = [.. _drafts.Where(draft => ProblemsOf(draft).Count > 0).Select(draft => draft.Id)];
    }

    private void Edit(ImportDraft draft) { _editing = draft.Id; _sheet = ImportSheet.Edit; }

    private void DoneEditing()
    {
        _editing = null;
        _sheet = ImportSheet.None;
        Recheck(regroup: true);
    }

    private void Change(ImportDraft draft, string field, string? value)
    {
        value ??= "";
        if (field == "name") draft.Name = value;
        else if (field == "phone")
        {
            // A number typed again is the owner's, not the photo's.
            if (value != draft.Phone) draft.NeedsCheck = false;
            draft.Phone = value;
        }
        else draft.Email = value;
        Recheck();
    }

    private void ItsRight(ImportDraft draft) { draft.NeedsCheck = false; Recheck(); }

    private void Remove(ImportDraft draft)
    {
        _drafts.Remove(draft);
        _editing = null;
        _sheet = ImportSheet.None;
        Recheck(regroup: true);
        if (_drafts.Count == 0) StartAgain();
    }

    // Nothing left to check: back to where the list came from.
    private void StartAgain()
    {
        var source = _source;
        Reset();
        _stage = source switch { Source.Photo => Stage.Photo, Source.File => Stage.File, Source.Contacts => Stage.Contacts, _ => Stage.Paste };
    }

    // ── Adding ───────────────────────────────────────────────────────────────────────────────────────────────
    private Task AddReadyAsync() { Recheck(); return AddAsync(Ready); }

    private async Task AddAsync(List<ImportDraft> drafts)
    {
        if (!Directory.CanImport || _stage != Stage.Review || drafts.Count == 0) return;
        _queue = drafts;
        _done = 0;
        _stage = Stage.Adding;
        StateHasChanged();
        var rows = drafts.Select(draft => new CustomerImportSaveRow(draft.Id, Guid.NewGuid(),
            new NewCustomer(draft.Name.Trim(), "whatsapp", draft.Number, draft.Address))).ToArray();
        try
        {
            _results = await CustomerImportWriter.SaveAsync(Directory, _workspace, rows, count =>
            {
                if (_disposed) return;
                _done = count;
                StateHasChanged();
            }, _life.Token);
        }
        catch (OperationCanceledException) { return; }
        _added = _results.Count(result => result.Outcome == CustomerImportOutcome.Added);
        _stage = Stage.Done;
    }

    private void Finish()
    {
        _allowLeave = true;
        if (_added > 0) Toasts.Show(_added == 1 ? "1 customer added." : $"{_added} customers added.");
        Nav.NavigateTo(MobileRoutes.Customers);
    }

    // ── Leaving, sheets, back ────────────────────────────────────────────────────────────────────────────────
    private bool HasWork => _stage is Stage.Review or Stage.Adding || _stage == Stage.Contacts && _chosenContacts.Count > 0
        || _stage == Stage.Paste && !string.IsNullOrWhiteSpace(_pasted);

    private void CheckLeave(LocationChangingContext context)
    {
        if (_allowLeave || !HasWork) { _allowLeave = false; return; }
        context.PreventNavigation();
        // Adding can't be stopped halfway: it finishes, then says what happened.
        if (_stage == Stage.Adding) return;
        _leaveTo = context.TargetLocation;
        _sheet = ImportSheet.Leave;
        StateHasChanged();
    }

    private void Leave()
    {
        _allowLeave = true;
        _sheet = ImportSheet.None;
        Nav.NavigateTo(_leaveTo ?? MobileRoutes.Customers);
    }

    private void CloseSheet()
    {
        if (_sheet == ImportSheet.Edit) { DoneEditing(); return; }
        _sheet = ImportSheet.None;
        _leaveTo = null;
    }

    private bool BackRequested()
    {
        if (_sheet != ImportSheet.None) { _ = InvokeAsync(() => { CloseSheet(); StateHasChanged(); }); return true; }
        if (_stage == Stage.Adding) return true;
        if (_stage == Stage.Done) { _ = InvokeAsync(Finish); return true; }
        if (!HasWork) return false;
        _ = InvokeAsync(() => { _leaveTo = MobileRoutes.Customers; _sheet = ImportSheet.Leave; StateHasChanged(); });
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        Host.BackRequested -= BackRequested;
        _life.Cancel();
        _life.Dispose();
    }
}
