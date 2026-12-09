using Microsoft.JSInterop;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// Composer Lab version 3 (designer, 13 November 2026): the reply bar only talks to the customer. Notes live in
/// customer details (tap the name/avatar), within the internal-note section, and also show in the conversation where
/// they were written. Long-press only offers Reply/Copy. Saved replies open from + in their own sheet.
/// </summary>
public partial class ConversationPage
{
    private readonly List<InboxNote> _notes = [];
    private enum ThreadSheet { None, Customer, Notes, NewNote, DeleteNote, Tasks, Media, SavedReplies, TaskQuestion, SavedEdit, SavedDelete }
    /// <summary>What the conversation's sheet shows, and where it was reached from (for Back).</summary>
    private ThreadSheet _panel, _panelFrom;
    private ThreadSheet _noteParent;
    private bool _addingNote, _deletingNote;
    private InboxNote? _noteToDelete;
    private int _notesRead;
    private string _noteText = "";
    private string? _noteError, _savedError;
    private string _savedSearch = "";
    private IReadOnlyList<InboxSavedReply>? _saved;
    private InboxChatMessage? _held;
    private bool _messageActionsOpen;
    private DotNetObjectReference<ConversationPage>? _self;

    private sealed record ThreadItem(DateTimeOffset At, InboxChatMessage? Message = null, InboxNote? Note = null,
        InboxChatEvent? Event = null);
    /// <summary>Messages, notes, the agent's questions and what was done to the chat's tasks, in time order, so each
    /// sits where it happened (as in the web Inbox). Older ones wait until their messages are loaded.</summary>
    private IEnumerable<ThreadItem> Timeline
    {
        get
        {
            var from = _before is null ? DateTimeOffset.MinValue : _messages.Select(message => message.ReceivedAt).DefaultIfEmpty(DateTimeOffset.MinValue).Min();
            return _messages.Select(message => new ThreadItem(message.ReceivedAt, Message: message))
                .Concat(_notes.Select(note => new ThreadItem(note.CreatedAt, Note: note)))
                .Concat(_work.EventsFor(_key).Where(item => item.At >= from).Select(item => new ThreadItem(item.At, Event: item)))
                .OrderBy(item => item.At);
        }
    }

    // How long a chat waits for its notes, so they arrive together; slower notes follow on their own.
    private static readonly TimeSpan NotesWait = TimeSpan.FromMilliseconds(1500);

    private Task<IReadOnlyList<InboxNote>?> StartNotes(int generation)
    {
        var request = ++_notesRead;
        _notesLoading = true; _notesError = null;
        return FetchNotesAsync(generation, request);
    }

    private async Task<IReadOnlyList<InboxNote>?> FetchNotesAsync(int generation, int request)
    {
        try { return await Notes.ListAsync(_workspace, _key, _read!.Token); }
        catch (OperationCanceledException) { return null; }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        { if (!_disposed && generation == _generation && request == _notesRead) _notesError = "Notes couldn't load. Try again."; return null; }
        finally { if (!_disposed && generation == _generation && request == _notesRead) _notesLoading = false; }
    }

    private void ApplyNotes(IReadOnlyList<InboxNote>? notes)
    {
        if (notes is null) return;
        _notes.Clear(); _notes.AddRange(notes);
        Session.KeepNotes(_workspace, _key, notes);
    }

    private async Task LateNotesAsync(Task<IReadOnlyList<InboxNote>?> read, int generation)
    {
        var notes = await read;
        if (_disposed || generation != _generation) return;
        ApplyNotes(notes);
        StateHasChanged();
    }

    private async Task LoadNotesAsync(int generation)
    {
        var request = ++_notesRead;
        _notesLoading = true; _notesError = null;
        try
        {
            var notes = await Notes.ListAsync(_workspace, _key, _read!.Token);
            if (_disposed || generation != _generation || request != _notesRead) return;
            ApplyNotes(notes);
            StateHasChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { if (!_disposed && generation == _generation && request == _notesRead) _notesError = "Notes couldn't load. Try again."; }
        finally { if (!_disposed && generation == _generation && request == _notesRead) { _notesLoading = false; StateHasChanged(); } }
    }

    private void OpenDetails()
    {
        _toolsOpen = false; _takeoverOpen = false; _noteError = null;
        _panel = ThreadSheet.Customer;
        if (!_customerLoading && (_customer is null || !TaskWork.Available)) _ = LoadCustomerAsync();
        if (!_customerMediaLoaded && !_customerMediaLoading) _ = LoadCustomerMediaAsync(true);
    }
    private string PanelTitle => SavedView ? SavedTitle : _panel switch { ThreadSheet.TaskQuestion => "Teammate question", ThreadSheet.SavedReplies => "Saved replies", ThreadSheet.NewNote => "Add internal note", ThreadSheet.DeleteNote => "Delete internal note?", ThreadSheet.Notes => "Internal notes", ThreadSheet.Tasks => "Customer tasks", ThreadSheet.Media => "Media & files", _ => "Customer details" };
    private void ClosePanel()
    {
        if (_addingNote || _deletingNote || _workBusy || _savedBusy) return;
        if (_panel is ThreadSheet.NewNote or ThreadSheet.DeleteNote) { ReturnFromNote(); return; }
        _panel = _panelFrom = ThreadSheet.None;
    }
    private void OpenNote()
    {
        if (_addingNote || !Notes.CanAddNote) return;
        EnterNoteView(ThreadSheet.NewNote);
    }
    private void OpenDeleteNote(InboxNote note)
    {
        if (_deletingNote || !Notes.CanDeleteNote || !_notes.Any(item => item.Id == note.Id)) return;
        _noteToDelete = note;
        EnterNoteView(ThreadSheet.DeleteNote);
    }
    private void EnterNoteView(ThreadSheet view)
    {
        _noteParent = _panel; _panelFrom = _panel; _panel = view; _noteError = null;
    }
    private void ReturnFromNote()
    {
        _panel = _noteParent; _panelFrom = _panel == ThreadSheet.Notes ? ThreadSheet.Customer : _customerParent;
        _noteToDelete = null; _noteError = null;
    }
    private void PanelBack()
    {
        if (_addingNote || _deletingNote || _workBusy || _savedBusy || _panelFrom == ThreadSheet.None) return;
        if (SavedView) { ReturnToSaved(); return; }
        if (_panel is ThreadSheet.TaskQuestion) { _panel = _panelFrom; _panelFrom = ThreadSheet.None; return; }
        if (_panel is ThreadSheet.NewNote or ThreadSheet.DeleteNote) { ReturnFromNote(); return; }
        if (_panel is ThreadSheet.Notes or ThreadSheet.Tasks or ThreadSheet.Media)
        { _panel = ThreadSheet.Customer; _panelFrom = _customerParent; }
        else { _panel = _panelFrom; _panelFrom = ThreadSheet.None; _noteError = null; }
    }
    private void SetNoteText(string? text) => _noteText = text ?? "";

    private async Task AddNoteAsync()
    {
        var text = _noteText.Trim();
        if (_addingNote || text.Length == 0 || text.Length > InboxNote.MaxLength) return;
        var generation = _generation; _addingNote = true; _noteError = null;
        try
        {
            var note = await Notes.AddAsync(_workspace, _key, text, null, _lifetime.Token);
            if (_disposed || generation != _generation) return;
            _notes.Add(note); _noteText = "";
            if (_panel == ThreadSheet.NewNote) ReturnFromNote();
            Toasts.Show("Note added for your team", ToastStatus.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException)
        { if (!_disposed) _noteError = "We couldn’t add that note. Check your connection and try again."; }
        finally { _addingNote = false; }
    }

    private async Task DeleteNoteAsync()
    {
        if (_deletingNote || _panel != ThreadSheet.DeleteNote || _noteToDelete is not { } note || !Notes.CanDeleteNote) return;
        var generation = _generation;
        _deletingNote = true; _noteError = null;
        try
        {
            await Notes.DeleteAsync(_workspace, _key, note.Id, _read!.Token);
            if (_disposed || generation != _generation) return;
            // Invalidate any earlier refresh so it can't put the note back after the server confirms.
            ++_notesRead; _notesLoading = false; _notesError = null;
            _notes.RemoveAll(item => item.Id == note.Id);
            ReturnFromNote();
            Toasts.Show("Internal note deleted.", ToastStatus.Success);
        }
        catch (OperationCanceledException) { }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            if (_disposed || generation != _generation) return;
            ReturnFromNote();
            await LoadNotesAsync(generation);
            if (!_disposed && generation == _generation && _notesError is null)
                Toasts.Show("That note is no longer available.", ToastStatus.Info);
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            if (!_disposed && generation == _generation)
                _noteError = error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }
                    ? "You don't have permission to delete this note." : "We couldn’t confirm deletion. Try again.";
        }
        finally { if (generation == _generation) _deletingNote = false; }
    }

    private async Task OpenSavedRepliesAsync()
    {
        _toolsOpen = false; _savedSearch = ""; _savedError = null; _panelFrom = ThreadSheet.None; _panel = ThreadSheet.SavedReplies;
        if (_saved is not null) return;
        try { _saved = await SavedReplies.ListAsync(_workspace, _lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException) { _savedError = "Saved replies aren’t available right now."; }
    }
    private IEnumerable<InboxSavedReply> SavedMatches => (_saved ?? []).Where(reply => _savedSearch.Length == 0
        || reply.Title.Contains(_savedSearch, StringComparison.OrdinalIgnoreCase) || reply.Text.Contains(_savedSearch, StringComparison.OrdinalIgnoreCase));
    private async Task UseSavedReplyAsync(InboxSavedReply reply)
    {
        _panel = ThreadSheet.None;
        if (_composer is not null) await _composer.InsertTextAsync(reply.Text);
    }

    [JSInvokable]
    public Task MessageHeld(string id) => InvokeAsync(async () =>
    {
        if (_disposed || _messages.FirstOrDefault(message => message.Id == id) is not { } message) return;
        var generation = _generation;
        await Device.HideKeyboardAsync();
        if (_disposed || generation != _generation) return;
        _held = message; _messageActionsOpen = true; StateHasChanged();
    });
    private async Task CopyHeldAsync()
    {
        _messageActionsOpen = false;
        if (_module is null || string.IsNullOrWhiteSpace(_held?.Text)) return;
        if (!await _module.InvokeAsync<bool>("copyText", _held.Text)) Toasts.Show("Couldn’t copy that message", ToastStatus.Info);
        else if (!await _module.InvokeAsync<bool>("systemConfirmsCopy")) Toasts.Show("Copied", ToastStatus.Info);
    }
}
