using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.JSInterop;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.DesignSystem.Mobile;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Services;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Features.Dashboard.Catalog.ConceptE;

namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>The phone's item page (designer, 23 November 2026): the web form's rules through <see cref="ItemEditor"/>,
/// photos uploaded as they're picked, and leaving with changes asks first. Nothing typed is greyed out while saving.</summary>
public partial class ProductPage
{
    [Inject] private ICatalogStore Store { get; set; } = default!;
    [Inject] private ICatalogPhotos PhotoStore { get; set; } = default!;
    [Inject] private IInboxAttachmentDevice Device { get; set; } = default!;
    [Inject] private AuroraInterop Interop { get; set; } = default!;
    [Inject] private NavigationManager Nav { get; set; } = default!;
    [Inject] private ToastService Toasts { get; set; } = default!;
    [Inject] private MobileHostState Host { get; set; } = default!;
    [Inject] private ProductImport Import { get; set; } = default!;

    [SupplyParameterFromQuery(Name = "id")] public string? Id { get; set; }
    [SupplyParameterFromQuery(Name = "new")] public string? Start { get; set; }
    /// <summary>An item being brought in (step 3), checked here before it's added.</summary>
    [SupplyParameterFromQuery(Name = "review")] public string? Review { get; set; }

    private ReviewDraft? _review;
    // Which item is showing: checking one item after another stays on this page, so it reloads when the address does.
    private string? _loaded;

    private enum PageSheet { None, Type, Category, NewCategory, AddPhoto, Photo, Variant, Delete, Discard }

    // A photo picked but not stored yet: uploading (Progress), or refused (Problem).
    private sealed class Pending
    {
        public string Key { get; } = "new-" + Guid.NewGuid().ToString("N");
        public required string Src { get; init; }
        public required byte[] Content { get; init; }
        public required string ContentType { get; init; }
        public double? Progress { get; set; } = 0;
        public string? Problem { get; set; }
        public Task Upload { get; set; } = Task.CompletedTask;
    }

    private readonly CancellationTokenSource _life = new();
    private CatalogEntry? _item;
    private ItemEditor? _editor;
    private List<string> _categories = [];
    private readonly List<Pending> _pending = [];
    private PageSheet _sheet;
    private ItemEditor.VersionRow? _held;
    private string? _error, _tileKey, _categoryError, _leaveTo;
    private string _categoryName = "";
    private bool _missing, _tried, _saving, _savingDraft, _deleting, _allowLeave, _disposed, _started;
    private Input? _nameField, _priceField, _stockField;
    private ElementReference _end;
    private InputFile? _input;
    private int _fileKey;
    private bool _clickPending;
    private InboxFileSource _source = InboxFileSource.Photos;

    private bool Connected => Store is not UnavailableCatalogStore;
    private bool Busy => _saving || _deleting;

    // ── Loading ──────────────────────────────────────────────────────────────────────────────────────────────
    protected override void OnInitialized() => Host.BackRequested += BackRequested;

    protected override async Task OnParametersSetAsync()
    {
        var key = $"{Id}|{Start}|{Review}";
        if (key == _loaded) return;
        _loaded = key;
        _item = null; _editor = null; _review = null; _missing = false; _tried = false; _error = null;
        _pending.Clear(); _allowLeave = false; _started = false; _sheet = PageSheet.None;
        if (!Connected) return;
        try
        {
            // The list as just read on Products, at once (designer, 7 December 2026: an item opens instantly); read
            // only when there's nothing kept, items and categories side by side.
            var kept = Store.Kept();
            var itemsRead = kept is null && Id is { Length: > 0 } && Review is not { Length: > 0 } ? Store.ListAsync(_life.Token) : null;
            _categories = kept is { } known ? [.. known.Categories] : [.. await Store.ListCategoriesAsync(_life.Token)];
            if (Review is { Length: > 0 } review)
            {
                // From the import's list: the draft as read (or as last checked), not the store.
                _review = Import.Find(review);
                if (_review is null) { _missing = true; return; }
                _item = _review.Item.Copy();
                _editor = new ItemEditor(_item);
            }
            else if (Id is { Length: > 0 } id)
            {
                _item = (kept?.Items ?? await itemsRead!).FirstOrDefault(item => item.Id == id);
                if (_item is null) { _missing = true; return; }
                _editor = new ItemEditor(_item);
            }
            else _editor = new ItemEditor(null);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _missing = true;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_clickPending && _input?.Element is { } element) { _clickPending = false; await Interop.ClickAsync(element); }
        if (_editor is null || _started) return;
        _started = true;
        // A new item starts where it was asked to: the camera, the gallery, or the name.
        switch (Start)
        {
            case "camera": await PickAsync(InboxFileSource.Camera); break;
            case "gallery": await PickAsync(InboxFileSource.Photos); break;
            case "type": if (_nameField is not null) await _nameField.FocusAsync(); break;
        }
    }

    // ── Photos ───────────────────────────────────────────────────────────────────────────────────────────────
    private IEnumerable<string> RejectedUrls => _item?.AiPhotos.Where(photo => photo.Rejected && photo.PhotoUrl is { Length: > 0 }).Select(photo => photo.PhotoUrl!) ?? [];

    private IReadOnlyList<MobilePhotoStrip.Tile> Tiles => [
        .. (_editor?.Photos ?? []).Select(url => new MobilePhotoStrip.Tile(url, url, Flagged: RejectedUrls.Contains(url))),
        .. _pending.Select(photo => new MobilePhotoStrip.Tile(photo.Key, photo.Src, photo.Problem is null ? photo.Progress : null, photo.Problem)),
    ];

    private int Room => Math.Max(0, ItemEditor.MaxPhotos - (_editor?.Photos.Count ?? 0) - _pending.Count);
    private MobilePhotoStrip.Tile? SelectedTile => Tiles.FirstOrDefault(tile => tile.Key == _tileKey);
    private int TileNumber(MobilePhotoStrip.Tile tile) => Tiles.ToList().FindIndex(each => each.Key == tile.Key) + 1;
    private string RejectedReason(string url) => _item?.AiPhotos.FirstOrDefault(photo => photo.PhotoUrl == url)?.Reason ?? "It doesn't seem to show the item.";

    private void OpenAddPhoto() => _sheet = PageSheet.AddPhoto;

    private void OpenTile(string key)
    {
        if (_pending.FirstOrDefault(photo => photo.Key == key) is { Problem: null }) return; // still uploading
        _tileKey = key;
        _sheet = PageSheet.Photo;
    }

    private async Task PickAsync(InboxFileSource source)
    {
        _sheet = PageSheet.None;
        if (Room == 0) { Toasts.Show($"Up to {ItemEditor.MaxPhotos} photos.", ToastStatus.Info); return; }
        _source = source;
        if (!Device.UsesNativePicker) { _fileKey++; _clickPending = true; StateHasChanged(); return; }
        try
        {
            var picked = source == InboxFileSource.Photos ? await Device.PickManyAsync(source, Room, _life.Token)
                : await Device.PickAsync(source, _life.Token) is { } one ? [one] : [];
            foreach (var photo in picked.Where(photo => photo.IsImage)) Add(photo.Content.ToArray(), photo.ContentType);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Toasts.ShowError(error is InvalidOperationException ? error.Message : "That photo couldn't be opened. Try another.");
        }
    }

    private async Task BrowserPickedAsync(InputFileChangeEventArgs args)
    {
        var skipped = 0;
        foreach (var file in args.GetMultipleFiles(Math.Max(args.FileCount, 1)))
        {
            if (Room == 0) { skipped++; continue; }
            try
            {
                // Shrunk before it's sent, as the web's photo picker does: a product photo needs about 1600 pixels.
                var shrunk = await file.RequestImageFileAsync("image/jpeg", 1600, 1600);
                await using var stream = shrunk.OpenReadStream(15 * 1024 * 1024, _life.Token);
                using var memory = new MemoryStream();
                await stream.CopyToAsync(memory, _life.Token);
                Add(memory.ToArray(), "image/jpeg");
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or JSException)
            { Toasts.ShowError($"{file.Name} couldn't be read. Try another photo."); }
        }
        _fileKey++;
        if (skipped > 0) Toasts.Show($"Up to {ItemEditor.MaxPhotos} photos. {skipped} {(skipped == 1 ? "wasn't" : "weren't")} added.", ToastStatus.Info);
    }

    // Shown at once and uploaded in the background, so the person carries on filling in the item.
    private void Add(byte[] content, string contentType)
    {
        var photo = new Pending { Src = $"data:{contentType};base64,{Convert.ToBase64String(content)}", Content = content, ContentType = contentType };
        _pending.Add(photo);
        photo.Upload = UploadAsync(photo);
    }

    private async Task UploadAsync(Pending photo)
    {
        photo.Problem = null; photo.Progress = 0;
        try
        {
            var stored = await PhotoStore.UploadAsync(photo.Content, photo.ContentType, new Progress(this, photo), _life.Token);
            if (_disposed || _editor is null || !_pending.Contains(photo)) return;
            _pending.Remove(photo);
            _editor.Photos.Add(stored);
        }
        catch (OperationCanceledException) { return; }
        catch (CatalogPhotoException refused) { photo.Problem = refused.Reason; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { photo.Problem = "It couldn't be uploaded. Check your connection and try again."; }
        if (!_disposed) await InvokeAsync(StateHasChanged);
    }

    private sealed class Progress(ProductPage page, Pending photo) : IProgress<double>
    {
        public void Report(double value) { photo.Progress = value; if (!page._disposed) _ = page.InvokeAsync(page.StateHasChanged); }
    }

    private Task RetryAsync(string key)
    {
        CloseSheet();
        if (_pending.FirstOrDefault(photo => photo.Key == key) is not { } photo) return Task.CompletedTask;
        photo.Upload = UploadAsync(photo);
        return Task.CompletedTask;
    }

    private void MakeCover(string key)
    {
        if (_editor is null || !_editor.Photos.Remove(key)) { CloseSheet(); return; }
        _editor.Photos.Insert(0, key);
        CloseSheet();
    }

    private void RemovePhoto(string key)
    {
        if (_editor is not null && !_editor.Photos.Remove(key)) _pending.RemoveAll(photo => photo.Key == key);
        _error = null;
        CloseSheet();
    }

    // ── Type and category ────────────────────────────────────────────────────────────────────────────────────
    private static string KindText(CatalogKind kind) => kind switch
    {
        CatalogKind.Food => "Meals, snacks, drinks, cakes",
        CatalogKind.Service => "Something you do: hair, tailoring, a class",
        CatalogKind.Digital => "Sent online: a guide, a template, a course",
        _ => "Something you sell: clothes, bags, beauty",
    };

    private IReadOnlyList<string> Categories => [.. _categories.Append(_editor?.Category ?? "")
        .Where(category => !string.IsNullOrWhiteSpace(category)).Distinct(StringComparer.CurrentCultureIgnoreCase)];

    private void OpenCategory() => _sheet = PageSheet.Category;
    private void PickCategory(string category) { if (_editor is not null) _editor.Category = category; _sheet = PageSheet.None; }
    private void StartCategory() { _categoryName = ""; _categoryError = null; _sheet = PageSheet.NewCategory; }

    // A new category is the item's at once; it joins the list when the item is saved (as an item's category does).
    private void AddCategory()
    {
        var name = _categoryName.Trim();
        if (name.Length is 0 or > 40) { _categoryError = "Enter a category name of 40 characters or fewer."; return; }
        if (Categories.Contains(name, StringComparer.CurrentCultureIgnoreCase)) { _categoryError = "This category already exists. Choose it from the list."; return; }
        _categories.Add(name);
        PickCategory(name);
    }

    // ── Saving ───────────────────────────────────────────────────────────────────────────────────────────────
    private async Task SaveAsync()
    {
        if (_editor is not { } editor || Busy) return;
        _tried = true; _error = null;
        if (editor.Issue() is { } issue)
        {
            // A field's own problem is said under that field, once; anything else by Save, at the end.
            _error = issue.Where is ItemEditor.Field.Name or ItemEditor.Field.Price or ItemEditor.Field.Stock ? null : issue.Message;
            switch (issue.Where)
            {
                case ItemEditor.Field.Name when _nameField is not null: await _nameField.FocusAsync(); break;
                case ItemEditor.Field.Price when _priceField is not null: await _priceField.FocusAsync(); break;
                case ItemEditor.Field.Stock when _stockField is not null: await _stockField.FocusAsync(); break;
                default: await ShowErrorAsync(); break;
            }
            return;
        }
        await PersistAsync(editor.Live(), draft: false);
    }

    private async Task SaveDraftAsync()
    {
        if (_editor is not { } editor || Busy) return;
        _tried = false; _error = null;
        if (editor.DraftIssue() is { } issue) { _error = issue; if (_nameField is not null) await _nameField.FocusAsync(); return; }
        await PersistAsync(editor.Draft(), draft: true);
    }

    private async Task PersistAsync(CatalogEntry entry, bool draft)
    {
        _saving = true; _savingDraft = draft;
        try
        {
            // Photos still uploading finish first; one that couldn't be added is said by name, never dropped.
            await Task.WhenAll(_pending.Select(photo => photo.Upload));
            if (_pending.FirstOrDefault(photo => photo.Problem is not null) is { } refused)
            {
                _error = $"Photo {TileNumber(Tiles.First(tile => tile.Key == refused.Key))} couldn't be added. {refused.Problem} Remove it, or tap it to try again.";
                await ShowErrorAsync();
                return;
            }
            entry.Photos = [.. _editor!.Photos];
            var isNew = _editor.IsNew;
            if (isNew) entry = await Store.CreateAsync(entry, _life.Token);
            else await Store.SaveAsync(entry, _life.Token);
            _allowLeave = true;
            Toasts.Show(draft ? $"{entry.Name} is saved in Drafts. Your agent won't use it yet." : isNew ? $"{entry.Name} is added." : $"{entry.Name} is updated.");
            Nav.NavigateTo(MobileRoutes.Products);
        }
        catch (OperationCanceledException) { }
        catch (CatalogPhotoException photo) { _error = $"Photo {photo.Number} couldn't be saved. {photo.Reason}"; await ShowErrorAsync(); }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _error = draft ? "We couldn't save this draft. Check your connection and try again." : "We couldn't save this item. Check your connection and try again.";
            await ShowErrorAsync();
        }
        finally { _saving = false; _savingDraft = false; }
    }

    private async Task ShowErrorAsync()
    {
        StateHasChanged();
        try { await Interop.ScrollIntoViewAsync(_end, "center"); }
        catch (Exception error) when (error is JSException or JSDisconnectedException or TaskCanceledException) { }
    }

    private async Task DeleteAsync()
    {
        if (_item is null || _deleting) return;
        _deleting = true;
        try
        {
            await Store.DeleteAsync(_item.Id, _life.Token);
            _allowLeave = true;
            _sheet = PageSheet.None;
            Toasts.Show($"{_item.Name} is deleted.");
            Nav.NavigateTo(MobileRoutes.Products);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _sheet = PageSheet.None;
            _error = "We couldn't delete this item. Check your connection and try again.";
            await ShowErrorAsync();
        }
        finally { _deleting = false; }
    }

    // ── Checking an item being brought in (step 3) ───────────────────────────────────────────────────────────
    private bool Reviewing => _review is not null;
    private string ReviewPrimary => Import.Single ? (_review?.Update == true ? "Update item" : "Add item")
        : _review is { } draft && Import.NextToReview(draft.Key) is not null ? "Confirm and next" : "Confirm";

    private void ChooseUpdate(bool update) { if (_review is not null) _review.Update = update; }

    // The item as checked goes back into the import; the next one to check opens, or the list once they're all checked.
    // A single item from a link is added from here.
    private async Task ConfirmAsync()
    {
        if (_editor is not { } editor || _review is not { } draft || Busy) return;
        _tried = true; _error = null;
        if (editor.Issue() is { } issue)
        {
            _error = issue.Where is ItemEditor.Field.Name or ItemEditor.Field.Price or ItemEditor.Field.Stock ? null : issue.Message;
            switch (issue.Where)
            {
                case ItemEditor.Field.Name when _nameField is not null: await _nameField.FocusAsync(); break;
                case ItemEditor.Field.Price when _priceField is not null: await _priceField.FocusAsync(); break;
                case ItemEditor.Field.Stock when _stockField is not null: await _stockField.FocusAsync(); break;
                default: await ShowErrorAsync(); break;
            }
            return;
        }
        var entry = editor.Live();
        if (!draft.Update) entry.Id = string.Empty;
        draft.Item = entry;
        draft.Reviewed = true;
        if (Import.Single) { await AddReviewedAsync(draft); return; }
        _allowLeave = true;
        Nav.NavigateTo(Import.NextToReview(draft.Key) is { } next ? MobileRoutes.ReviewProduct(next.Key) : MobileRoutes.ProductImport);
    }

    private void PreviousItem()
    {
        if (_review is not { } draft || Import.Previous(draft.Key) is not { } previous || _editor is null) return;
        // What was typed here is kept on the draft, still to confirm.
        var entry = _editor.Live();
        if (!draft.Update) entry.Id = string.Empty;
        draft.Item = entry;
        _allowLeave = true;
        Nav.NavigateTo(MobileRoutes.ReviewProduct(previous.Key));
    }

    private async Task AddReviewedAsync(ReviewDraft draft)
    {
        _saving = true;
        try
        {
            await Task.WhenAll(_pending.Select(photo => photo.Upload));
            var entry = draft.Item.Copy();
            entry.Photos = [.. _editor!.Photos];
            if (draft.Update && draft.Match is not null) await Store.SaveAsync(entry, _life.Token);
            else { entry.Id = string.Empty; entry = await Store.CreateAsync(entry, _life.Token); }
            if (draft.Post is { } post) Import.Brought.Add(post.Id);
            Import.Clear();
            _allowLeave = true;
            Toasts.Show(draft.Update ? $"{entry.Name} is updated." : $"{entry.Name} is added.");
            Nav.NavigateTo(MobileRoutes.Products);
        }
        catch (OperationCanceledException) { }
        catch (CatalogPhotoException photo) { _error = $"Photo {photo.Number} couldn't be saved. {photo.Reason}"; await ShowErrorAsync(); }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { _error = "We couldn't save this item. Check your connection and try again."; await ShowErrorAsync(); }
        finally { _saving = false; }
    }

    // ── Leaving, sheets, back ────────────────────────────────────────────────────────────────────────────────
    private bool HasChanges => _editor is { } editor && (editor.HasChanges || _pending.Count > 0);

    private Task CheckLeaveAsync(LocationChangingContext context)
    {
        if (_allowLeave || !HasChanges) return Task.CompletedTask;
        context.PreventNavigation();
        if (!Busy) { _leaveTo = context.TargetLocation; _sheet = PageSheet.Discard; StateHasChanged(); }
        return Task.CompletedTask;
    }

    private Task DiscardAsync()
    {
        _allowLeave = true;
        _sheet = PageSheet.None;
        Nav.NavigateTo(_leaveTo ?? MobileRoutes.Products);
        return Task.CompletedTask;
    }

    private string SheetTitle => _sheet switch
    {
        PageSheet.Type => "Item type",
        PageSheet.Category => "Category",
        PageSheet.NewCategory => "New category",
        PageSheet.AddPhoto => "Add a photo",
        PageSheet.Photo => SelectedTile is { } tile ? $"Photo {TileNumber(tile)}" : "Photo",
        PageSheet.Variant => _held is { } row && ItemEditor.NameOf(row) is { Length: > 0 } name ? name : "Variant",
        PageSheet.Delete => _item is { } item ? $"Delete {item.Name}?" : "Delete this item?",
        PageSheet.Discard => _editor?.IsNew == true ? "Discard this item?" : "Discard your changes?",
        _ => "",
    };

    private void CloseSheet() { _sheet = PageSheet.None; _held = null; _tileKey = null; _leaveTo = null; }

    // Android's back closes an open sheet first, then asks before leaving with changes.
    private bool BackRequested()
    {
        if (_sheet != PageSheet.None) { _ = InvokeAsync(() => { CloseSheet(); StateHasChanged(); }); return true; }
        if (_allowLeave || !HasChanges) return false;
        _ = InvokeAsync(() => { _leaveTo = Reviewing ? MobileRoutes.ProductImport : MobileRoutes.Products; _sheet = PageSheet.Discard; StateHasChanged(); });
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
