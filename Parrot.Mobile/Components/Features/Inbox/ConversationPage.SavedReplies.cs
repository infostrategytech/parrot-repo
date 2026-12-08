using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// Saved replies, added, changed and deleted from the composer's sheet (designer, 7 December 2026: "we need to be able to
/// edit and delete it"; the web manages them in the Inbox too). Chosen from three directions (a ⋯ on each row, holding a
/// row, a preview first): tapping a reply inserts it, as before, and holding it opens Edit and Delete in a small menu
/// beside it, as holding a message does ("a popover, not a new modal"). New saved reply sits above the list. The form and
/// the delete question reshape the same sheet; Back returns to the list. Only people who can reply manage them.
/// </summary>
public partial class ConversationPage
{
    private bool _savedBusy;
    private ElementReference _savedList;
    private IJSObjectReference? _savedHold;
    private bool _savedMenuOpen;

    private static string SavedAnchor(string id) => "mobile-saved-" + string.Concat(id.Where(char.IsLetterOrDigit));

    // The held reply's menu: Edit or Delete, then the sheet reshapes.
    private void SavedMenu(Action<InboxSavedReply> then)
    {
        _savedMenuOpen = false;
        if (_savedPicked is { } reply) then(reply);
    }
    private InboxSavedReply? _savedPicked;
    private string _savedTitle = "", _savedText = "";
    private string? _savedFormError;

    private bool CanManageSaved => SavedReplies.CanManage;
    private bool SavedView => _panel is ThreadSheet.SavedEdit or ThreadSheet.SavedDelete;

    // The list is held like the Inbox's, 450ms; moving the finger (a scroll) cancels, and a tap still inserts.
    private async Task SyncSavedHoldAsync(IJSObjectReference module)
    {
        var wanted = _panel == ThreadSheet.SavedReplies && CanManageSaved;
        if (!wanted) _savedMenuOpen = false;
        if (wanted && _savedHold is null)
        {
            try { _savedHold = await module.InvokeAsync<IJSObjectReference>("bindQueue", _savedList, _self ??= DotNetObjectReference.Create(this), nameof(SavedReplyHeld)); }
            catch (Exception error) when (error is JSException or JSDisconnectedException or OperationCanceledException) { }
        }
        else if (!wanted && _savedHold is not null) await ReleaseSavedHoldAsync();
    }

    private async Task ReleaseSavedHoldAsync()
    {
        if (_savedHold is not { } hold) return;
        _savedHold = null;
        try { await hold.InvokeVoidAsync("dispose"); await hold.DisposeAsync(); }
        catch (Exception error) when (error is JSException or JSDisconnectedException) { }
    }

    [JSInvokable]
    public Task SavedReplyHeld(string id) => InvokeAsync(() =>
    {
        if (_panel != ThreadSheet.SavedReplies || _savedBusy || (_saved ?? []).FirstOrDefault(reply => reply.Id == id) is not { } reply) return;
        _savedPicked = reply;
        _savedMenuOpen = true;
        StateHasChanged();
    });

    private void OpenSavedDelete(InboxSavedReply reply) => EnterSavedView(ThreadSheet.SavedDelete, reply);

    private void OpenSavedEdit(InboxSavedReply? reply)
    {
        _savedTitle = reply?.Title ?? "";
        _savedText = reply?.Text ?? "";
        EnterSavedView(ThreadSheet.SavedEdit, reply);
    }

    private void EnterSavedView(ThreadSheet view, InboxSavedReply? reply)
    {
        if (_savedBusy) return;
        _savedPicked = reply;
        _savedFormError = null;
        _panelFrom = ThreadSheet.SavedReplies;
        _panel = view;
    }

    private void ReturnToSaved()
    {
        if (_savedBusy) return;
        _panel = ThreadSheet.SavedReplies;
        _panelFrom = ThreadSheet.None;
        _savedPicked = null;
        _savedFormError = null;
    }

    private void SetSavedTitle(string? value) { _savedTitle = value ?? ""; _savedFormError = null; }
    private void SetSavedText(string? value) { _savedText = value ?? ""; _savedFormError = null; }

    private bool SavedFormReady => _savedTitle.Trim().Length > 0 && _savedText.Trim().Length > 0;

    private async Task SaveSavedAsync()
    {
        var title = _savedTitle.Trim();
        var text = _savedText.Trim();
        if (_savedBusy) return;
        if (title.Length == 0 || text.Length == 0) { _savedFormError = "Add a title and the reply."; return; }
        if (title.Length > InboxSavedReply.MaxTitle) { _savedFormError = $"Keep the title under {InboxSavedReply.MaxTitle} characters."; return; }
        if (text.Length > InboxSavedReply.MaxText) { _savedFormError = $"Keep the reply under {InboxSavedReply.MaxText} characters."; return; }
        _savedBusy = true;
        var editing = _savedPicked;
        try
        {
            var saved = editing is null
                ? await SavedReplies.CreateAsync(_workspace, title, text, _lifetime.Token)
                : await SavedReplies.UpdateAsync(_workspace, editing.Id, title, text, _lifetime.Token);
            var list = (_saved ?? []).ToList();
            var index = editing is null ? -1 : list.FindIndex(reply => reply.Id == editing.Id);
            if (index >= 0) list[index] = saved; else list.Insert(0, saved);
            _saved = list;
            _savedBusy = false;
            ReturnToSaved();
            Toasts.Show(editing is null ? "Saved reply added." : "Saved reply updated.", ToastStatus.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _savedFormError = error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.BadRequest } bad && !string.IsNullOrWhiteSpace(bad.Message)
                ? bad.Message : "It couldn’t be saved. Check your connection and try again.";
        }
        finally { _savedBusy = false; }
    }

    private async Task DeleteSavedAsync()
    {
        if (_savedBusy || _savedPicked is not { } reply) return;
        _savedBusy = true;
        try
        {
            await SavedReplies.DeleteAsync(_workspace, reply.Id, _lifetime.Token);
            _saved = (_saved ?? []).Where(item => item.Id != reply.Id).ToList();
            _savedBusy = false;
            ReturnToSaved();
            Toasts.Show("Saved reply deleted.", ToastStatus.Success);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or NotSupportedException)
        {
            _savedFormError = "It couldn’t be deleted. Check your connection and try again.";
        }
        finally { _savedBusy = false; }
    }

    private string SavedTitle => _panel switch
    {
        ThreadSheet.SavedEdit => _savedPicked is null ? "New saved reply" : "Edit saved reply",
        ThreadSheet.SavedDelete => "Delete saved reply?",
        _ => _savedPicked?.Title ?? "Saved reply",
    };
}
