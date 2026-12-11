using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Services;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>Step 3's import page: posts, a link, or a price list (a photo, an Excel or CSV file, or pasted words), read
/// into drafts (the web's PostDraft, ReviewDraft, readers and PriceListParser), then the review list. Posts, links and
/// photos need reading the frontend can't do yet (the demo only); files and pasted words are read here, so they always work.</summary>
public partial class ProductImportPage
{
    [Inject] private ICatalogStore Store { get; set; } = default!;
    [Inject] private IOfferingDiscovery Discovery { get; set; } = default!;
    [Inject] private ICaptionReader Reader { get; set; } = default!;
    [Inject] private IPriceListReader Lists { get; set; } = default!;
    [Inject] private IInboxAttachmentDevice Device { get; set; } = default!;
    [Inject] private IPriceSheetPicker SheetPicker { get; set; } = default!;
    [Inject] private ProductImport Import { get; set; } = default!;
    [Inject] private AuroraInterop Interop { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "from")] public string? From { get; set; }

    private enum Stage { Link, Posts, List, Columns, Reading, Review }
    private enum ImportSheet { None, Channel, Preview, Leave, NameColumn, PriceColumn }

    // The web's price list window's words (PriceListDialog).
    private const string PastePlaceholder = "One item a line, with its price. For example:\nAnkara kaftan - 25,000\nSmall chops (50 pieces) 18k\nGele tying 8000";
    private const long MaxSheetBytes = 5 * 1024 * 1024;

    private readonly CancellationTokenSource _life = new();
    private Stage _stage = Stage.Posts;
    private ImportSheet _sheet;
    private ProductImport.Kind _kind = ProductImport.Kind.Posts;
    private List<CatalogEntry> _items = [];
    private List<SocialPost>? _posts;
    private readonly HashSet<string> _chosen = [];
    private SocialPost? _preview;
    private string _search = "";
    private string? _channel, _link, _error, _leaveTo;
    private bool _showAll, _postsFailed, _busy, _allowLeave, _disposed, _started, _clickPending, _errorIsFailure;
    private Input? _linkField;
    private InputFile? _input;
    private int _fileKey;
    private InboxFileSource _source = InboxFileSource.Photos;
    // A price list: how it comes in, what was pasted, and a file's columns.
    private ImportSource _listWay = ImportSource.Photo;
    private string? _text, _fileName;
    private PriceSheet? _priceSheet;
    private List<PriceListLine> _lines = [];
    private int _nameColumn, _priceColumn;
    private bool _pickingSheet;

    private string Title => _stage switch { Stage.Link => "Add from a post link", Stage.Review => "Review items", Stage.List => "Import a price list", Stage.Columns => "Check the columns", _ => "Choose your posts" };

    // The web's three ways in, as one choice; a photo only where it can be read.
    private IReadOnlyList<SegmentedOption<ImportSource>> ListWays => Lists.CanReadPhotos
        ? [new(ImportSource.Photo, "Photo"), new(ImportSource.Sheet, "Excel or CSV"), new(ImportSource.Paste, "Paste text")]
        : [new(ImportSource.Sheet, "Excel or CSV"), new(ImportSource.Paste, "Paste text")];

    protected override async Task OnInitializedAsync()
    {
        Host.BackRequested += BackRequested;
        try { _items = [.. await Store.ListAsync(_life.Token)]; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException) { _items = []; }
        // Coming back from an item being checked: the review list, as it was left.
        if (From is null && Import.Active) { _kind = Import.From; _stage = Stage.Review; return; }
        switch (From)
        {
            case "link": _kind = ProductImport.Kind.Link; _stage = Stage.Link; break;
            case "list": _kind = ProductImport.Kind.List; _stage = Stage.List; _listWay = Lists.CanReadPhotos ? ImportSource.Photo : ImportSource.Sheet; break;
            default: _kind = ProductImport.Kind.Posts; _stage = Stage.Posts; await LoadPostsAsync(); break;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_clickPending && _input?.Element is { } element) { _clickPending = false; await Interop.ClickAsync(element); }
        if (_started) return;
        _started = true;
        if (_stage == Stage.Link && _linkField is not null) await _linkField.FocusAsync();
    }

    // ── Posts ────────────────────────────────────────────────────────────────────────────────────────────────
    // The connected social channels; in the demo, as if all three were (the web's PostChannels rule).
    private static IReadOnlyList<string> Channels => PostChannels.Connected([], demo: true, preview: null);

    private async Task LoadPostsAsync()
    {
        _posts = null; _postsFailed = false;
        try
        {
            var recent = await Discovery.ListRecentPostsAsync(_life.Token);
            _posts = [.. recent.Concat(DemoPosts.More).Where(post => Channels.Contains(post.Channel)).DistinctBy(post => post.Id).OrderBy(post => post.DaysAgo)];
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or InvalidOperationException) { _posts = []; _postsFailed = true; }
    }

    // Why a post can't be chosen: it's already on the list, or old enough that its price may be out of date.
    private string? Unavailable(SocialPost post) =>
        Import.Brought.Contains(post.Id) || PostDraft.Existing(post, _items) is not null ? "Already added"
        : post.DaysAgo > PostDraft.OldAfterDays ? "Over 3 months old" : null;

    private List<SocialPost> Filtered => [.. (_posts ?? []).Where(post => _channel is null || post.Channel == _channel)
        .Where(post => _search.Trim().Length == 0 || post.Caption.Contains(_search.Trim(), StringComparison.CurrentCultureIgnoreCase))];
    private List<SocialPost> Choosable => [.. Filtered.Where(post => Unavailable(post) is null)];
    private List<SocialPost> VisiblePosts => _showAll ? Filtered : Choosable;

    private void Toggle(string id) { if (!_chosen.Remove(id)) _chosen.Add(id); }

    private static string Excerpt(string caption) => caption.Length > 80 ? caption[..80].TrimEnd() + "…" : caption;

    private async Task ReadPostsAsync()
    {
        var posts = (_posts ?? []).Where(post => _chosen.Contains(post.Id)).ToList();
        if (posts.Count == 0) return;
        _stage = Stage.Reading;
        StateHasChanged();
        try
        {
            var drafts = new List<ReviewDraft>();
            foreach (var post in posts)
            {
                var reading = await Reader.ReadAsync(post.Caption, _life.Token);
                drafts.Add(ReviewDraft.FromPost(PostDraft.From(post, reading, _items)));
            }
            Import.Start(ProductImport.Kind.Posts, drafts, ReviewSource.Posts(posts));
            foreach (var post in posts) Import.Seen.Add(post.Id);
            _stage = Stage.Review;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or InvalidOperationException)
        {
            _stage = Stage.Posts;
            Toasts.ShowError("We couldn't read those posts. Check your connection and try again.");
        }
    }

    // ── A post link ──────────────────────────────────────────────────────────────────────────────────────────
    private async Task ReadLinkAsync()
    {
        var link = (_link ?? string.Empty).Trim();
        if (_busy) return;
        if (link.Length == 0) { _error = "Paste the link to your post."; return; }
        if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) { _error = "Paste the whole link, starting with https://"; return; }
        _busy = true; _error = null;
        try
        {
            var result = await Discovery.AnalyzeLinkAsync(link, _life.Token);
            if (result.Suggestions.FirstOrDefault() is not { } found) { _error = "We couldn't find a post at that link."; return; }
            var post = new SocialPost($"link-{Guid.NewGuid():N}", found.SourceChannel, found.SourceImageUrl, found.SourceExcerpt, found.SourceLabel, link, found.SourceDaysAgo);
            var reading = await Reader.ReadAsync(post.Caption, _life.Token);
            var draft = ReviewDraft.FromPost(PostDraft.From(post, reading, _items));
            Import.Start(ProductImport.Kind.Link, [draft], ReviewSource.Posts([post]));
            _allowLeave = true;
            Nav.NavigateTo(MobileRoutes.ReviewProduct(draft.Key), replace: true);
        }
        catch (UnauthorizedAccessException) { _error = "That post is private or no longer there. Try another link."; }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or InvalidOperationException) { _error = "We couldn't open that link. Check it and try again."; }
        finally { _busy = false; }
    }

    // ── A photo of a price list ──────────────────────────────────────────────────────────────────────────────
    private async Task PickListPhotoAsync(InboxFileSource source)
    {
        _source = source;
        _pickingSheet = false;
        _error = null;
        if (!Device.UsesNativePicker) { _fileKey++; _clickPending = true; StateHasChanged(); return; }
        try
        {
            var photo = await Device.PickAsync(source, _life.Token);
            if (photo is null) return;
            await ReadListAsync(photo.Content.ToArray(), photo.ContentType);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        { Toasts.ShowError(error is InvalidOperationException ? error.Message : "That photo couldn't be opened. Try another."); }
    }

    private async Task BrowserFileAsync(InputFileChangeEventArgs args)
    {
        if (_pickingSheet) { await BrowserSheetAsync(args); return; }
        try
        {
            var shrunk = await args.File.RequestImageFileAsync("image/jpeg", 2000, 2000);
            await using var stream = shrunk.OpenReadStream(15 * 1024 * 1024, _life.Token);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory, _life.Token);
            await ReadListAsync(memory.ToArray(), "image/jpeg");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Microsoft.JSInterop.JSException)
        { Toasts.ShowError("That photo couldn't be read. Try another."); }
    }

    private async Task ReadListAsync(byte[] content, string contentType)
    {
        _stage = Stage.Reading;
        StateHasChanged();
        try
        {
            using var stream = new MemoryStream(content);
            var lines = await Lists.ReadPhotoAsync(stream, contentType, _life.Token);
            if (lines.Count == 0) { _stage = Stage.List; _error = "We couldn't read any items in that photo. Try a closer, clearer photo taken in good light."; return; }
            Import.Start(ProductImport.Kind.List, [.. lines.Select((line, index) => ReviewDraft.FromLine(line, index, _items))], new ReviewSource(ImportSource.Photo, []));
            _stage = Stage.Review;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or NotSupportedException or InvalidOperationException)
        { _stage = Stage.List; _error = "We couldn't read that photo. Check your connection and try again."; }
    }

    // ── An Excel or CSV file, or pasted words (read here, as the web reads them) ─────────────────────────────────
    private async Task PickSheetAsync()
    {
        _error = null;
        if (!SheetPicker.Native) { _pickingSheet = true; _fileKey++; _clickPending = true; StateHasChanged(); return; }
        try
        {
            if (await SheetPicker.PickAsync(_life.Token) is { } picked) ReadSheet(picked.Name, picked.Content);
        }
        catch (OperationCanceledException) { }
        catch (InvalidDataException error) { _error = error.Message; }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        { _error = "That file couldn't be opened. Try another."; }
    }

    private async Task BrowserSheetAsync(InputFileChangeEventArgs args)
    {
        var file = args.File;
        if (file.Size > MaxSheetBytes) { _error = "That file is over 5 MB. Keep only the sheet with your items, then try again."; return; }
        try
        {
            using var memory = new MemoryStream();
            await using (var stream = file.OpenReadStream(MaxSheetBytes, _life.Token)) await stream.CopyToAsync(memory, _life.Token);
            ReadSheet(file.Name, memory.ToArray());
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Microsoft.JSInterop.JSException)
        { _error = "That file couldn't be opened. Try another."; }
    }

    // The web's checks and words, then its columns step: which column has the names, and which the prices.
    private void ReadSheet(string name, byte[] content)
    {
        _error = null;
        _fileName = name;
        if (name.EndsWith(".xls", StringComparison.OrdinalIgnoreCase)) { _error = "This is an older Excel file (.xls). In Excel, save it as .xlsx or CSV, then choose it again."; return; }
        if (!name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)) { _error = "Choose an Excel (.xlsx) or CSV file."; return; }
        if (content.Length > MaxSheetBytes) { _error = "That file is over 5 MB. Keep only the sheet with your items, then try again."; return; }
        try
        {
            using var memory = new MemoryStream(content);
            var sheet = PriceListParser.ParseSpreadsheet(memory, name);
            if (sheet.Rows.Count == 0) { _error = "That file's first sheet is empty. Put your items on the first sheet, then try again."; return; }
            _priceSheet = sheet;
            PickColumns(sheet.NameColumn, sheet.PriceColumn);
            if (_lines.Count == 0) { _priceSheet = null; _error = "We couldn't find any item names in that file."; return; }
            _stage = Stage.Columns;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or InvalidOperationException)
        { _error = "We couldn't read that file. Open it in Excel, save it as .xlsx or CSV, then try again."; }
    }

    private void PickColumns(int nameColumn, int priceColumn)
    {
        if (_priceSheet is null) return;
        _nameColumn = Math.Max(0, nameColumn);
        _priceColumn = Math.Max(0, priceColumn);
        _sheet = ImportSheet.None;
        _lines = [.. _priceSheet.Lines(_nameColumn, _priceColumn)];
        _error = _lines.Count == 0 ? "There are no names in that column. Choose another." : null;
    }

    private void ContinueColumns()
    {
        if (_lines.Count == 0) return;
        StartList(_lines, new ReviewSource(ImportSource.Sheet, [], FileName: _fileName));
    }

    private void ReadPasted()
    {
        _error = null;
        var lines = PriceListParser.ParseText(_text ?? string.Empty);
        if (lines.Count == 0) { _error = "We couldn't find any items. Put one item on each line with its price, for example: Ankara kaftan - 25,000."; return; }
        StartList(lines, new ReviewSource(ImportSource.Paste, []));
    }

    private void StartList(IReadOnlyList<PriceListLine> lines, ReviewSource source)
    {
        Import.Start(ProductImport.Kind.List, [.. lines.Select((line, index) => ReviewDraft.FromLine(line, index, _items))], source);
        _stage = Stage.Review;
        _text = null;
    }

    private static string PriceOf(PriceListLine line) => line.Price is { } price ? CurrencyAmount.Format(price, CurrencyAmount.Code(line.CurrencyCode)) : "No price";

    // ── The review list ──────────────────────────────────────────────────────────────────────────────────────
    private List<ReviewDraft> Included => [.. Import.Drafts.Where(draft => draft.Include)];

    private static string DraftName(ReviewDraft draft) => draft.Item.Name.Trim().Length > 0 ? draft.Item.Name : "Untitled item";

    // The web's statuses: Left out, To review, Needs details, Ready.
    private static (string Label, StatusTone Tone) Status(ReviewDraft draft) =>
        !draft.Include ? ("Left out", StatusTone.Neutral)
        : !draft.Reviewed ? ("To review", StatusTone.Info)
        : !draft.Ready ? ("Needs details", StatusTone.Warning)
        : ("Ready", StatusTone.Success);

    private string SourceLine => Import.From == ProductImport.Kind.List ? Import.Source?.FileName is { Length: > 0 } file ? $"From {file}." : "From your price list."
        : Import.Source is { Channels.Count: > 0 } source ? $"From your {PostChannels.Names(source.Channels)} posts." : "From your posts.";

    private string ReadyLine
    {
        get
        {
            var ready = Included.Count(draft => draft.Ready);
            return Included.Count == 0 ? "" : $"{ready} of {Included.Count} ready.";
        }
    }

    private void Open(ReviewDraft draft) { _allowLeave = true; Nav.NavigateTo(MobileRoutes.ReviewProduct(draft.Key)); }

    // Added together once every chosen one is checked (as the web): new ones created, matches updated.
    private async Task AddAllAsync()
    {
        if (_busy) return;
        var drafts = Included;
        if (drafts.Count == 0) return;
        if (drafts.FirstOrDefault(draft => !draft.Ready) is { } waiting)
        {
            _errorIsFailure = false;
            _error = waiting.Reviewed ? $"{DraftName(waiting)} needs a few more details. Open it to finish." : "Check each item before it's added. Tap one to review it.";
            return;
        }
        _busy = true; _error = null;
        int added = 0, updated = 0;
        try
        {
            foreach (var draft in drafts)
            {
                var entry = draft.Item.Copy();
                entry.Status = CatalogStatus.Live; entry.EditorDraft = null; entry.Import = Import.Tag;
                if (draft.Update && draft.Match is not null) { await Store.SaveAsync(entry, _life.Token); updated++; }
                else { entry.Id = string.Empty; await Store.CreateAsync(entry, _life.Token); added++; }
                Import.Drafts.Remove(draft);
                if (draft.Post is { } post) Import.Brought.Add(post.Id);
            }
            var said = (added, updated) switch
            {
                (_, 0) => added == 1 ? "1 item added." : $"{added} items added.",
                (0, _) => updated == 1 ? "1 item updated." : $"{updated} items updated.",
                _ => $"{added} added, {updated} updated.",
            };
            Toasts.Show(said);
            // Left-out items were the person's choice: they aren't kept for later.
            Import.Clear();
            _allowLeave = true;
            Nav.NavigateTo(MobileRoutes.Products);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _errorIsFailure = true;
            _error = added + updated == 0 ? "We couldn't add these items. Check your connection and try again."
                : $"{added + updated} saved, but not the rest. Check your connection and try again; the rest are still here.";
        }
        finally { _busy = false; }
    }

    // ── Leaving, sheets, back ────────────────────────────────────────────────────────────────────────────────
    private bool HasWork => _stage == Stage.Review && Import.Active || _stage == Stage.Posts && _chosen.Count > 0 || _stage == Stage.Columns
        || _stage == Stage.List && _listWay == ImportSource.Paste && !string.IsNullOrWhiteSpace(_text);

    private Task CheckLeaveAsync(LocationChangingContext context)
    {
        // Checking an item keeps the list; anything else asks first.
        if (_allowLeave || !HasWork || context.TargetLocation.Contains("review=", StringComparison.Ordinal)) { _allowLeave = false; return Task.CompletedTask; }
        context.PreventNavigation();
        _leaveTo = context.TargetLocation;
        _sheet = ImportSheet.Leave;
        StateHasChanged();
        return Task.CompletedTask;
    }

    private Task LeaveAsync()
    {
        Import.Clear();
        _allowLeave = true;
        _sheet = ImportSheet.None;
        Nav.NavigateTo(_leaveTo ?? MobileRoutes.Products);
        return Task.CompletedTask;
    }

    private string SheetTitle => _sheet switch
    {
        ImportSheet.Channel => "Where it was posted",
        ImportSheet.Preview => "Post",
        ImportSheet.Leave => "Leave this import?",
        ImportSheet.NameColumn => "The column with names",
        ImportSheet.PriceColumn => "The column with prices",
        _ => "",
    };

    private void CloseSheet() { _sheet = ImportSheet.None; _preview = null; _leaveTo = null; }

    private bool BackRequested()
    {
        if (_sheet != ImportSheet.None) { _ = InvokeAsync(() => { CloseSheet(); StateHasChanged(); }); return true; }
        // The columns step goes back to choosing the file, as the window's own step does.
        if (_stage == Stage.Columns) { _ = InvokeAsync(() => { _stage = Stage.List; _priceSheet = null; _lines = []; StateHasChanged(); }); return true; }
        if (!HasWork) return false;
        _ = InvokeAsync(() => { _leaveTo = MobileRoutes.Products; _sheet = ImportSheet.Leave; StateHasChanged(); });
        return true;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        Host.BackRequested -= BackRequested;
        _life.Cancel();
        _life.Dispose();
        return ValueTask.CompletedTask;
    }
}
