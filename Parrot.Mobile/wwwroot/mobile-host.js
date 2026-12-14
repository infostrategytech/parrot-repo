// Viewport/appearance only. No product data, permissions or network calls.
export function inspectionOptions() {
    const root = document.documentElement;
    return [root.dataset.theme === 'aurora-dark', Number(root.style.getPropertyValue('--ds-mobile-text-scale')) > 1];
}
export function setInspectionOptions(dark, large) {
    document.documentElement.dataset.theme = dark ? 'aurora-dark' : 'aurora-light';
    document.documentElement.style.setProperty('--ds-mobile-text-scale', large ? '1.5' : '1');
}
export function setMobileAppearance(dark) {
    document.documentElement.dataset.theme = dark ? 'aurora-dark' : 'aurora-light';
    if (document.documentElement.dataset.mobileHost === 'native') {
        try { localStorage.setItem('aurora-theme-preview', dark ? 'aurora-dark' : 'aurora-light'); } catch { }
    }
}
// The theme: aurora-light, aurora-dark or system (Match my device), as the web keeps it (index.html, yaraTheme).
export function themeChoice() {
    return window.yaraTheme?.get() ?? (document.documentElement.dataset.theme || 'system');
}
export function setThemeChoice(value) {
    if (window.yaraTheme) window.yaraTheme.set(value);
    else document.documentElement.dataset.theme = value === 'aurora-dark' ? 'aurora-dark' : 'aurora-light';
}
// Frosted glass on the tab bar, or the clearer glass (Settings, Appearance). Kept on this phone only.
export function glassFrosted() {
    return document.documentElement.dataset.mobileGlass !== 'clear';
}
export function setGlassFrosted(frosted) {
    const root = document.documentElement;
    if (frosted) delete root.dataset.mobileGlass; else root.dataset.mobileGlass = 'clear';
    try { localStorage.setItem('yara-mobile-glass', frosted ? 'frost' : 'clear'); } catch { }
}
// The chat's background (the chat's options menu): mist, dots, doodles or plain. Kept on this phone only.
export function chatBackground() {
    return document.documentElement.dataset.chatBackground || 'mist';
}
export function setChatBackground(value) {
    document.documentElement.dataset.chatBackground = value;
    try { localStorage.setItem('yara-chat-background', value); } catch { }
}
export function bindMobileHost(dotnet) {
    const root = document.documentElement;
    const viewport = window.visualViewport;
    let disposed = false;
    let frame = 0;
    let previousTheme;
    let fullHeight = viewport?.height ?? window.innerHeight;
    let viewportWidth = window.innerWidth;
    // Keyboard following (Android; Platforms/Android/KeyboardFollower.cs reports every frame of the keyboard's slide).
    // `keyboard` is where it is now; `committed` is how much the layout has been shortened for it. While it slides,
    // the message bar (and, in a conversation, the messages) ride on top of it with transforms; the layout is
    // shortened once, when it has finished opening, and lengthened as soon as it starts closing, without anything on
    // screen moving at that moment. Without the native reports (iPhone, browser) the visual viewport drives it.
    let keyboard = 0, committed = 0, drawnHeight = 0, reported = false;
    // A keyboard can also change height without sliding (Gboard adds its number row for a password field): no native
    // report comes, only the web view's resize. `settled` is the visible height once the last slide finished.
    let sliding = false, settled = 0, settleUntil = 0;
    const safeBottom = () => parseFloat(root.style.getPropertyValue('--ds-mobile-safe-bottom')) || 0;
    // How far each part must rise to sit where the shortened layout will put it: the keyboard's height, less what the
    // layout already gives up, less the gesture-bar inset that an open keyboard replaces. The floating tab bar never
    // rides: the keyboard slides over it, and it is hidden while the keyboard is up (app.css; designer, 13 November).
    // A page's own action bar does ride (designer, 23 November 2026): "Read list" or "Continue" sits just above the
    // keyboard, as in native forms. It floats at the same place before and after the layout shortens, so its rise
    // keeps the gesture-bar inset.
    function riders() {
        const frame = document.querySelector?.('.mobile-frame');
        const shortened = Math.max(0, fullHeight - drawnHeight);
        const rise = inset => Math.max(0, keyboard - shortened - inset);
        const parts = [];
        // A sheet open over the page rides the keyboard by itself. It is drawn inside the conversation, so if the
        // conversation rose too the sheet would move twice and fly past its place (designer, 15 November 2026); the page
        // behind it is dimmed and still, so it stays put.
        const sheets = [...(document.querySelectorAll?.('.mobile-sheet') ?? [])];
        if (frame && sheets.length === 0) {
            const floating = frame.classList.contains('mobile-frame--floating-footer');
            const footer = frame.querySelector('.mobile-frame__footer');
            const ownBar = floating && footer?.querySelector('.mobile-action-bar');
            // A text box sits 8px above the keyboard, as the Inbox's does (designer, 7 December 2026: Knowledge's floated
            // 24px above it): its gesture-bar inset goes under the keyboard, its own 8px stays.
            const box = !!ownBar && ownBar.classList.contains('mobile-composer');
            const lift = ownBar ? rise(box ? safeBottom() : 0) : floating ? 0 : rise(safeBottom());
            if (footer) parts.push([footer, lift]);
            // In a conversation the messages rise with the bar, as in WhatsApp; elsewhere the page stays put and only
            // the focused field is brought into view once the keyboard is up.
            const content = frame.classList.contains('mobile-frame--overlay-header') && frame.querySelector('.mobile-frame__content');
            if (content) parts.push([content, rise(safeBottom())]);
        }
        for (const sheet of sheets) parts.push([sheet, rise(safeBottom())]);
        return parts;
    }
    // What was lifted last time: a part that stops riding (a sheet opened over it while the keyboard was up) is put
    // back, or it stayed raised after the sheet closed (designer, 7 December 2026: Knowledge's box stuck halfway up).
    let lifted = new Set();
    function ride() {
        const now = new Set();
        for (const [element, lift] of riders()) { element.style.translate = lift ? `0 ${-lift}px` : ''; if (lift) now.add(element); }
        for (const element of lifted) if (!now.has(element) && element.isConnected) element.style.translate = '';
        lifted = now;
    }
    // Shortens or lengthens the layout for the keyboard, keeping the messages exactly where they are on screen.
    function commit(height) {
        const content = document.querySelector?.('.mobile-frame--overlay-header .mobile-frame__content');
        const before = content ? parseFloat(content.style.translate?.split(' ')[1]) || 0 : 0;
        // Read before resizing: a taller layout pulls the position back on its own, which must not count twice.
        const top = content?.scrollTop ?? 0;
        committed = height;
        update();
        ride();
        const after = content ? parseFloat(content.style.translate?.split(' ')[1]) || 0 : 0;
        if (content && before !== after) content.scrollTop = top + after - before;
    }
    window.yaraKeyboard = (phase, height, target) => {
        if (disposed) return;
        reported = true;
        keyboard = height;
        if (phase === 'start') sliding = true;
        if (phase === 'start' && target < committed) commit(target);   // closing: lengthen first, then ride down
        else if (phase === 'end') {                                  // opened (or settled): shorten now
            sliding = false;
            commit(height);
            // The web view shrinks its own visible area just after; take that as the settled height, not as a change.
            settleUntil = performance.now() + 600;
            settled = viewport?.height ?? window.innerHeight;
        }
        else { update(); ride(); }   // also catches the WebView's own scroll, which can lag its event by a frame
    };
    function update() {
        if (disposed) return;
        // Pinch zoom is not a keyboard: leave zoom/panning to the user.
        const field = document.activeElement;
        if (!viewport || Math.abs(viewport.scale - 1) < 0.01) {
            const measured = viewport?.height ?? window.innerHeight;
            // Native AdjustResize can shrink innerHeight too: compare with the
            // last full-height viewport, not innerHeight minus visualViewport.
            if (window.innerWidth !== viewportWidth) { fullHeight = measured; viewportWidth = window.innerWidth; }
            fullHeight = Math.max(fullHeight, measured);
            // A keyboard the page follows itself (Android) shortens the layout here. The WebView also shrinks its
            // visible area, but only once the keyboard has stopped: with the native reports, they alone decide.
            const height = reported ? fullHeight - committed : Math.min(measured, fullHeight - committed);
            drawnHeight = height;
            root.style.setProperty('--ds-mobile-viewport-height', `${height}px`);
            // Android may pan the visual viewport after a drag beginning on a
            // focused composer, without resizing it or scrolling the document.
            // Follow that position as well as height; never cancel the user's gesture.
            root.style.setProperty('--ds-mobile-viewport-top', `${viewport?.offsetTop ?? 0}px`);
            const editing = field?.matches('input, textarea, [contenteditable="true"]');
            // Tapping Send can blur the field before the keyboard finishes
            // dismissing. Keep its inset until the visible viewport recovers.
            root.dataset.mobileKeyboard = (editing || root.dataset.mobileKeyboard === 'open') && fullHeight - height > 100 ? 'open' : 'closed';
            if (editing) field.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'instant' });
        }
        // A sheet opening or closing changes who rides without a keyboard report: settle them on every focus change.
        if (reported) ride();
    }
    function schedule() { cancelAnimationFrame(frame); frame = requestAnimationFrame(update); }
    // Android's WebView still shrinks and scrolls its visible area as the keyboard starts to open. With the native
    // keyboard reports, follow that scroll in the same frame (these events fire just before the frame is drawn);
    // a frame late, the page flicked down and back before riding up with the keyboard.
    function follow() {
        if (!reported) { schedule(); return; }
        cancelAnimationFrame(frame);
        const measured = viewport?.height ?? window.innerHeight;
        if (sliding || committed <= 0 || (viewport && Math.abs(viewport.scale - 1) >= 0.01)) { update(); return; }
        if (performance.now() < settleUntil) { settled = measured; update(); return; }
        // Open and still: the keyboard grew (or shrank) by what the visible area lost (or gained). Follow it.
        const change = settled - measured;
        settled = measured;
        if (Math.abs(change) > 8) { keyboard = Math.max(0, committed + change); commit(keyboard); } else update();
    }
    function theme() {
        const dark = root.dataset.theme === 'aurora-dark';
        if (dark === previousTheme) return;
        previousTheme = dark;
        dotnet.invokeMethodAsync('SetDarkMode', dark).catch(error => {
            if (!disposed) console.warn('Mobile appearance could not be synchronised.', error);
        });
    }
    // iPhone web views only show a pressed (:active) look when the page listens for touches. An empty, passive
    // listener turns every row, tab and button's pressed state on there; Android shows them either way.
    const press = () => {};
    document.addEventListener('touchstart', press, { passive: true });
    // Send keeps the keyboard up, as chat apps do: the tap doesn't move focus off the message field (the click still
    // sends). Controls opt in with data-keep-keyboard. While sending, the field is read-only, not disabled, for the same
    // reason (MobileMessageComposer).
    const keepKeyboard = event => { if (event.target.closest?.('[data-keep-keyboard]')) event.preventDefault(); };
    document.addEventListener('mousedown', keepKeyboard, true);
    // Long-pressing a tab, button or link opens no browser menu (link preview, open in new tab); the app's own
    // long-press actions still run, since only the browser's default is stopped.
    const noLinkMenu = event => { if (event.target.closest?.('a, button, [role="button"], [role="tab"]')) event.preventDefault(); };
    document.addEventListener('contextmenu', noLinkMenu);
    const noDrag = event => { if (event.target.closest?.('a, img')) event.preventDefault(); };
    document.addEventListener('dragstart', noDrag);
    const observer = new MutationObserver(theme);
    observer.observe(root, { attributes: true, attributeFilter: ['data-theme'] });
    window.addEventListener('resize', schedule);
    viewport?.addEventListener('resize', follow);
    viewport?.addEventListener('scroll', follow);
    document.addEventListener('focusin', schedule);
    document.addEventListener('focusout', schedule);
    schedule(); theme();
    return { dispose() {
        disposed = true;
        delete window.yaraKeyboard;
        keyboard = committed = 0;
        for (const [element] of riders()) element.style.translate = '';
        cancelAnimationFrame(frame);
        observer.disconnect();
        window.removeEventListener('resize', schedule);
        viewport?.removeEventListener('resize', follow);
        viewport?.removeEventListener('scroll', follow);
        document.removeEventListener('focusin', schedule);
        document.removeEventListener('focusout', schedule);
        document.removeEventListener('touchstart', press);
        document.removeEventListener('mousedown', keepKeyboard, true);
        document.removeEventListener('contextmenu', noLinkMenu);
        document.removeEventListener('dragstart', noDrag);
        root.style.removeProperty('--ds-mobile-viewport-height');
        root.style.removeProperty('--ds-mobile-viewport-top');
        delete root.dataset.mobileKeyboard;
    }};
}
