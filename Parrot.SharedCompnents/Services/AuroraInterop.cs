using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Parrot.SharedComponents.Services;

/// <summary>
/// The typed face of wwwroot/js/aurora-interop.js. Components inject this
/// instead of IJSRuntime so that the set of things this app does in JavaScript
/// stays visible in one file rather than spreading as string literals.
/// </summary>
public sealed class AuroraInterop : IAsyncDisposable
{
    private readonly Lazy<Task<IJSObjectReference>> _module;

    public AuroraInterop(IJSRuntime js)
    {
        _module = new Lazy<Task<IJSObjectReference>>(() =>
            js.InvokeAsync<IJSObjectReference>("import", "./_content/Parrot.SharedComponents/js/aurora-interop.js").AsTask());
    }

    /// <summary>
    /// Holds focus inside <paramref name="container"/> until disposed, then
    /// returns it to wherever it was. Dispose it in the component's own
    /// DisposeAsync, not in an event handler.
    /// </summary>
    public async Task<IAsyncDisposable> TrapFocusAsync(ElementReference container)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("trapFocus", container);
        return new Handle(handle);
    }

    /// <summary>
    /// Holds background interaction and scroll until this content modal closes.
    /// </summary>
    public async Task<IAsyncDisposable> HoldModalEnvironmentAsync(ElementReference container)
    {
        var module = await _module.Value;
        return new Handle(await module.InvokeAsync<IJSObjectReference>("holdModalEnvironment", container));
    }

    /// <summary>
    /// Traps focus and calls <paramref name="escapeMethod"/> on
    /// <paramref name="escapeTarget"/> when Escape is pressed, and for no other key.
    /// </summary>
    public async Task<IAsyncDisposable> TrapFocusAsync<T>(ElementReference container, DotNetObjectReference<T> escapeTarget, string escapeMethod)
        where T : class
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("trapFocus", container, escapeTarget, escapeMethod);
        return new Handle(handle);
    }

    /// <summary>
    /// Calls back with whether the query matches, immediately and on change.
    /// </summary>
    public async Task<IAsyncDisposable> ObserveMediaAsync<T>(
        string query, DotNetObjectReference<T> reference, string method) where T : class
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("observeMedia", query, reference, method);
        return new Handle(handle);
    }

    /// <summary>
    /// Calls a component method when Escape is pressed until the returned
    /// handle is disposed. Intended for non-modal drawers and popovers that do
    /// not trap focus.
    /// </summary>
    public async Task<IAsyncDisposable> BindEscapeAsync<T>(DotNetObjectReference<T> reference, string method, ElementReference? owner = null)
        where T : class
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("bindEscape", reference, method, owner);
        return new Handle(handle);
    }

    /// <summary>Remembers a non-modal panel's trigger and restores it on disposal without trapping focus.</summary>
    public async Task<IAsyncDisposable> RememberFocusAsync()
    {
        var module = await _module.Value;
        return new Handle(await module.InvokeAsync<IJSObjectReference>("rememberFocus"));
    }

    /// <summary>Waits for a drawer's inert attribute to clear before focusing it after a server render.</summary>
    public async Task<bool> FocusWhenInteractiveAsync(ElementReference element) =>
        await (await _module.Value).InvokeAsync<bool>("focusWhenInteractive", element);

    /// <summary>
    /// Focuses the element on Ctrl+key (⌘+key on a Mac), for as long as the
    /// returned handle lives. Handled in the browser, so no keystroke reaches
    /// the server.
    /// </summary>
    public async Task<IAsyncDisposable> BindFocusShortcutAsync(ElementReference element, string key)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("bindFocusShortcut", element, key);
        return new Handle(handle);
    }

    /// <summary>
    /// Opens a hidden file input. The browser only raises the picker for a
    /// genuine click on the input, so a styled button has to forward one.
    /// </summary>
    /// <summary>The browser's time zone (an IANA id), or null when it can't say.</summary>
    public async Task<string?> TimeZoneAsync()
    {
        var module = await _module.Value;
        return await module.InvokeAsync<string?>("timeZone");
    }

    public async Task ClickAsync(ElementReference element)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("clickElement", element);
    }

    /// <summary>
    /// Loads a classic script once, on first use, and waits for it. For heavy
    /// libraries a single screen needs, so they stay off every other page's
    /// first paint.
    /// </summary>
    public async Task EnsureScriptAsync(string url)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("ensureScript", url);
    }

    /// <summary>Whether the page is on screen: false in a background tab or a minimised window.</summary>
    public async Task<bool> IsPageVisibleAsync()
    {
        var module = await _module.Value;
        return await module.InvokeAsync<bool>("isPageVisible");
    }

    /// <summary>Copies text to the clipboard. Silently does nothing if the browser refuses.</summary>
    public async Task CopyAsync(string value)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("copyText", value);
    }

    /// <summary>Reports whether copying succeeded, so security codes never get a false Copied confirmation.</summary>
    public async Task<bool> TryCopyAsync(string value) => await (await _module.Value).InvokeAsync<bool>("copyText", value);

    /// <summary>Local text-file download only. A true result means started, not that the file was saved.</summary>
    public async Task<bool> SaveTextFileAsync(string value, string fileName) => await (await _module.Value).InvokeAsync<bool>("saveTextFile", value, fileName);

    /// <summary>Only focuses an element inside the calling dialog; never steals focus into another surface.</summary>
    public async Task<bool> FocusWithinAsync(ElementReference container, string id) => await (await _module.Value).InvokeAsync<bool>("focusWithin", container, id);

    /// <summary>Downloads a media URL without navigating away. Returns false when the browser cannot fetch it.</summary>
    public async Task<bool> DownloadAsync(string url, string fileName)
    {
        var module = await _module.Value;
        return await module.InvokeAsync<bool>("downloadFile", url, fileName);
    }

    /// <summary>
    /// Keeps Enter from adding a newline to <paramref name="textarea"/> until
    /// disposed, so the component's keydown handler can send instead.
    /// </summary>
    public async Task<IAsyncDisposable> SubmitOnEnterAsync(ElementReference textarea)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("submitOnEnter", textarea);
        return new Handle(handle);
    }

    /// <summary>Grows a textarea with its text up to its CSS max-height, until disposed.</summary>
    public async Task<IAsyncDisposable> AutoGrowAsync(ElementReference textarea)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("autoGrow", textarea);
        return new Handle(handle);
    }

    /// <summary>
    /// Mirrors a password manager's late autofill into the field's normal
    /// input event, so a Blazor form receives the same value the browser shows.
    /// </summary>
    public async Task<IAsyncDisposable> BindAutofillAsync(ElementReference input)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("bindAutofill", input);
        return new Handle(handle);
    }

    /// <summary>Opt-in numeric editing, enforced locally so server latency cannot move the caret.</summary>
    public async Task<IAsyncDisposable> BindNumberInputAsync<T>(ElementReference input, DotNetObjectReference<T> target) where T : class
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("bindNumberInput", input, target);
        return new Handle(handle);
    }

    /// <summary>Inserts text at the field's caret (or over its selection) and returns the field's new text.</summary>
    public async Task<string?> InsertAtCaretAsync(ElementReference element, string text, bool focus = true)
    {
        var module = await _module.Value;
        return await module.InvokeAsync<string?>("insertAtCaret", element, text, focus);
    }

    /// <summary>Selects a piece of a field's text, with the focus; false when the text isn't in it.</summary>
    public async Task<bool> SelectTextAsync(ElementReference element, string text)
    {
        var module = await _module.Value;
        return await module.InvokeAsync<bool>("selectText", element, text);
    }

    /// <summary>Sets a field's text directly, for fields left uncontrolled so renders cannot overwrite typing.</summary>
    public async Task SetValueAsync(ElementReference element, string value, bool focus = false)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("setValue", element, value, focus);
    }

    /// <summary>
    /// What was typed or autofilled into this field before the page was live,
    /// now put in it with the focus and caret, or null. Call once, on the
    /// field's first render.
    /// </summary>
    [Obsolete("The rail has no hover tooltips (designer, 21 October 2026).")]
    public async Task FollowRailTooltipsAsync(ElementReference rail)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("followRailTooltips", rail);
    }

    public async Task<string?> TakeEarlyAsync(ElementReference element)
    {
        var module = await _module.Value;
        return await module.InvokeAsync<string?>("takeEarly", element);
    }

    /// <summary>Drops anything but digits (up to <paramref name="max"/>) from what the field shows now.</summary>
    public async Task KeepDigitsAsync(ElementReference element, int max)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("keepDigits", element, max);
    }

    /// <summary>
    /// Keeps room at the end of <paramref name="scroller"/> for a footer that
    /// floats over it, measuring the first visible footer card plus a small gap into
    /// <paramref name="property"/>. Follows size changes only while the reader is at the end,
    /// until the handle is disposed.
    /// </summary>
    public async Task<IAsyncDisposable> ReserveUnderAsync(ElementReference scroller, ElementReference footer, string property)
    {
        var module = await _module.Value;
        var handle = await module.InvokeAsync<IJSObjectReference>("reserveUnder", scroller, footer, property);
        return new Handle(handle);
    }

    public Task ScrollToBottomAsync(ElementReference element) => ScrollToBottomAsync(element, true);

    /// <summary>Non-forced updates preserve reading position on an opt-in measured chat footer.</summary>
    public async Task ScrollToBottomAsync(ElementReference element, bool force)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("scrollToBottom", element, force);
    }

    public async Task ClearSelectionAsync()
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("clearSelection");
    }

    /// <summary>Opens a menu upward when it would not fit below (see placeMenu).</summary>
    [Obsolete("Menus float in the top layer now: FloatMenuAsync places them and keeps them on screen.")]
    public async Task PlaceMenuAsync(ElementReference menu)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("placeMenu", menu);
    }

    /// <summary>
    /// Draws a menu in the browser's top layer against its trigger, so a dialog or a panel that scrolls
    /// can't cut it off (see floatMenu). <paramref name="layer"/> carries the popover attribute;
    /// <paramref name="menu"/> is what gets placed inside it.
    /// </summary>
    public async Task FloatMenuAsync(ElementReference layer, ElementReference anchor, ElementReference menu, bool alignEnd = false, bool matchWidth = false, bool beside = false)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("floatMenu", layer, anchor, menu, alignEnd, matchWidth, beside);
    }
    public async Task<IAsyncDisposable> BindContextMenuAsync(ElementReference layer, ElementReference anchor, ElementReference menu, string anchorId, bool alignEnd, bool focusMenu)
    {
        var module = await _module.Value;
        return new Handle(await module.InvokeAsync<IJSObjectReference>("floatMenu", layer, anchor, menu, alignEnd, false, false, anchorId, focusMenu));
    }

    /// <summary>Keeps the content modal's native scrollbar inside its end padding, until disposed.</summary>
    /// <summary>
    /// Keeps a content modal centred while its content grows or shrinks, easing it to the new height instead of
    /// jumping. Dispose to let it go.
    /// </summary>
    public async Task<IAsyncDisposable> SmoothModalHeightAsync(ElementReference surface)
    {
        var module = await _module.Value;
        return new Handle(await module.InvokeAsync<IJSObjectReference>("smoothModalHeight", surface));
    }

    /// <summary>
    /// Lets a surface leave with its exit animation ("is-leaving" in its stylesheet) instead of vanishing when its
    /// component removes it. Call once it is on screen; it looks after itself from then on.
    /// </summary>
    public async Task LeaveGentlyAsync(ElementReference element, int durationMs)
    {
        try { await (await _module.Value).InvokeVoidAsync("leaveGently", element, durationMs); }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException) { }
    }

    /// <summary>The element glides to where the next re-render puts it, rather than jumping (a few seconds' watch).</summary>
    public async Task GlideNextMoveAsync(ElementReference element, int durationMs = 300)
    {
        try { await (await _module.Value).InvokeVoidAsync("glideNextMove", element, durationMs); }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException or TaskCanceledException) { }
    }

    public async Task<IAsyncDisposable> BalanceModalGutterAsync(ElementReference body)
    {
        var module = await _module.Value;
        return new Handle(await module.InvokeAsync<IJSObjectReference>("balanceModalGutter", body));
    }

    /// <summary>Scrolls an element into view: to the top ("start", the default), or "center".</summary>
    public async Task ScrollIntoViewAsync(ElementReference element, string block = "start")
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("scrollIntoView", element, block);
    }

    public async Task<string?> ReadStorageAsync(string key)
    {
        var module = await _module.Value;
        return await module.InvokeAsync<string?>("readStorage", key);
    }

    public async Task WriteStorageAsync(string key, string value)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("writeStorage", key, value);
    }

    public async Task RemoveStorageAsync(string key)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("removeStorage", key);
    }

    public async Task SetThemeAsync(string theme)
    {
        var module = await _module.Value;
        await module.InvokeVoidAsync("setTheme", theme);
    }

    public async Task<string> GetThemeAsync()
    {
        var module = await _module.Value;
        return await module.InvokeAsync<string>("getTheme");
    }

    public async ValueTask DisposeAsync()
    {
        if (!_module.IsValueCreated) return;
        try
        {
            var module = await _module.Value;
            await module.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // The page is going away; there is no module left to release.
        }
    }

    /// <summary>A JS-side subscription that has to be released from C#.</summary>
    private sealed class Handle(IJSObjectReference reference) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await reference.InvokeVoidAsync("release");
                await reference.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                // Same as above: nothing to release on a page that has gone.
            }
        }
    }
}
