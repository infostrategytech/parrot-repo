// Mobile-only motion: transforms/opacity, never animated blur or layout. Values follow Emil Kowalski's rules (read
// from github.com/emilkowalski/skills): frequent actions move least, exits are faster than entrances, a drag tracks
// the finger 1:1, and anything a gesture can touch uses transitions, which can be taken over mid-way.
export function reducedMotion() {
    return matchMedia('(prefers-reduced-motion: reduce)').matches
        || document.documentElement.dataset.mobileReducedMotion === 'true';
}
const easing = 'cubic-bezier(0.2, 0.8, 0.2, 1)';
const animate = (element, frames, duration, delay = 0) => {
    element.getAnimations().forEach(animation => animation.cancel());
    return element.animate(frames, { duration, easing, delay }).finished.catch(() => {});
};
// Reduce motion is gentler, not none (Emil Kowalski): what would travel fades in briefly instead, with no movement.
export const gentle = [{ opacity: .4 }, { opacity: 1 }];
export const gentleTime = 150;

// ── Sheets ── The entrance is CSS only (MobileSheet.razor.css, @starting-style), so it starts on the first frame.
const sheetCurve = 'cubic-bezier(0.32, 0.72, 0, 1)';
const sheetClose = 260;      // faster than the 450ms entrance
const sheetSettle = 320;     // springing back after a drag that didn't close it
const sheetFade = 150;       // reduce motion: a fade, no travel
const flick = 0.3;           // px per ms downward: a flick closes the sheet however short the drag (between Vaul's 0.4 and Emil's 0.11)
const sheetMorph = 420;      // a change of height (Sheet Lab, designer, 15 November 2026)
// The card is already on screen, so its height eases in and out (Emil Kowalski: ease-in-out for things moving on
// screen). The drawer curve rushed the start and showed an empty card collapsing (designer, 15 November 2026).
const sheetMorphCurve = 'cubic-bezier(0.645, 0.045, 0.355, 1)';
const viewSwap = 240;                                // old out and new in, as exact mirrors on one curve
const viewReshape = 48;                             // a change of height that counts as reshaping
const viewEase = 'cubic-bezier(0.23, 1, 0.32, 1)';
const contentOf = surface => surface.querySelector('[data-mobile-sheet-content]');
// Sets the card to its content's height, easing from wherever it is now (even mid-way through another change).
function fitSheet(surface, content, animate) {
    const from = surface.offsetHeight;
    const to = content.offsetHeight;
    surface.mobileSheetMorph?.cancel();
    surface.style.height = `${to}px`;
    // Only a change of content eases. When the keyboard opens or closes, the room changes, not the content: the sheet
    // follows the keyboard at once instead of easing after it (designer, 15 November 2026: it flew up, then settled).
    const keyboard = document.documentElement.dataset.mobileKeyboard ?? '', cap = parseFloat(getComputedStyle(content).maxHeight) || Infinity;
    const roomChanged = keyboard !== surface.mobileSheetKeyboard || cap !== surface.mobileSheetCap;
    surface.mobileSheetKeyboard = keyboard; surface.mobileSheetCap = cap;
    if (!animate || roomChanged || reducedMotion() || Math.abs(to - from) < 2) return;
    surface.mobileSheetMorph = surface.animate([{ height: `${from}px` }, { height: `${to}px` }], { duration: sheetMorph, easing: sheetMorphCurve });
}
// Another sheet's content is coming: a still copy of the current content fades out on top with a soft blur, and the
// live content hides until the new content has rendered into it (enterSheetView).
export function leaveSheetView(surface) {
    const content = contentOf(surface);
    if (!content) return;
    surface.querySelector('.mobile-sheet__leaving')?.remove();
    surface.mobileSheetFrom = content.offsetHeight;
    const ghost = content.cloneNode(true);
    ghost.classList.add('mobile-sheet__leaving');
    ghost.removeAttribute('data-mobile-sheet-content');
    for (const element of ghost.querySelectorAll('[id], [data-mobile-sheet-handle]')) { element.removeAttribute('id'); element.removeAttribute('data-mobile-sheet-handle'); }
    ghost.setAttribute('aria-hidden', 'true'); ghost.inert = true;
    surface.append(ghost);
    const body = content.querySelector('.mobile-sheet__body');
    const copy = ghost.querySelector('.mobile-sheet__body');
    if (body && copy) { copy.scrollTop = body.scrollTop; body.scrollTop = 0; }
    content.style.opacity = '0';
    ghost.style.transformOrigin = '50% 0';
    surface.mobileSheetGhost = ghost;
}
export function enterSheetView(surface) {
    const content = contentOf(surface);
    if (!content) return;
    content.style.removeProperty('opacity');
    content.style.transformOrigin = '50% 0';
    const ghost = surface.mobileSheetGhost; surface.mobileSheetGhost = null;
    const done = () => ghost?.remove();
    const reshapes = Math.abs(content.offsetHeight - (surface.mobileSheetFrom ?? content.offsetHeight)) > viewReshape;
    if (reducedMotion()) { ghost?.remove(); content.animate(gentle, { duration: gentleTime }); return; }
    // The same duration and curve both ways, so what the old content loses the new gains at that moment: the card is
    // never empty (that read as a flash), and the outgoing blur keeps the brief overlap from reading as one page.
    ghost?.animate([{ opacity: 1, filter: 'blur(0px)' }, { opacity: 0, filter: `blur(${reshapes ? 4 : 2}px)` }],
        { duration: viewSwap, easing: sheetMorphCurve, fill: 'forwards' }).finished.then(done, done);
    content.animate([{ opacity: 0, transform: 'translateY(6px)' }, { opacity: 1, transform: 'none' }],
        { duration: viewSwap, easing: sheetMorphCurve, fill: 'backwards' });
}
const scrimOf = surface => surface.parentElement?.querySelector?.('.mobile-sheet-scrim');
// Puts the sheet `y` px below its open place, with the dimming lightening to match; instantly while a finger drags it.
function placeSheet(surface, y, duration) {
    const scrim = scrimOf(surface);
    const height = surface.offsetHeight || 1;
    surface.style.transition = duration ? `transform ${duration}ms ${sheetCurve}` : 'none';
    surface.style.transform = y ? `translateY(${y}px)` : 'none';
    if (scrim) {
        scrim.style.transition = duration ? `opacity ${duration}ms ${sheetCurve}` : 'none';
        scrim.style.opacity = String(Math.min(1, Math.max(0, 1 - y / height)));
    }
}
function sheetOffset(surface) {
    const transform = getComputedStyle(surface).transform;
    return transform && transform !== 'none' ? new DOMMatrixReadOnly(transform).m42 : 0;
}
// Past its open place the sheet resists, more the further it goes (friction, not a hard stop).
const resist = (distance, size) => (1 - 1 / (distance * 0.55 / size + 1)) * size;

export function bindSheet(surface, dotnet) {
    const header = surface.querySelector('[data-mobile-sheet-handle]');
    // Always as tall as its content: the first fit is instant, every later change of content eases.
    const content = contentOf(surface);
    let fitted = false;
    const sizes = new ResizeObserver(() => { if (content) fitSheet(surface, content, fitted); fitted = true; });
    if (content) sizes.observe(content);
    // Opened again while it was closing: carry on from where it is, back up to open.
    if (surface.mobileSheetClosing) {
        delete surface.mobileSheetClosing;
        for (const element of [surface, scrimOf(surface)]) element?.style && ['transition', 'transform', 'opacity'].forEach(key => element.style.removeProperty(key));
    }
    let pointer = null, start = 0, origin = 0, offset = 0, samples = [];
    // One drag, from wherever it began: the header (pointer events, any input) or anywhere else on the sheet (touch).
    function begin(y, time) {
        start = y;
        // Take over from the entrance or a settle at the sheet's current place, so nothing jumps.
        origin = offset = sheetOffset(surface);
        samples = [{ y, t: time }];
        placeSheet(surface, offset, 0);
    }
    function drag(y, time) {
        const raw = origin + y - start;
        offset = raw >= 0 ? raw : -resist(-raw, surface.offsetHeight || 1);
        samples.push({ y, t: time });
        while (samples.length > 2 && time - samples[0].t > 100) samples.shift();
        placeSheet(surface, offset, 0);
    }
    function finish(time) {
        // Only the last 100ms counts: dragging, pausing and then lifting is not a flick.
        const recent = samples.filter(sample => time - sample.t <= 100);
        const first = recent[0], last = recent.at(-1);
        const velocity = last && first && last.t > first.t ? (last.y - first.y) / (last.t - first.t) : 0;
        const far = offset > Math.min(120, (surface.offsetHeight || 0) * 0.25);
        // A sheet that must be finished (data-sheet-locked) only stretches and settles back.
        if (offset > 0 && (far || velocity > flick) && surface.dataset.sheetLocked !== 'true') {
            // Carry on downwards from the finger, then let the page close it (which waits for this same exit).
            closeSheet(surface);
            dotnet.invokeMethodAsync('OnEscapeAsync');
        }
        else placeSheet(surface, 0, reducedMotion() ? sheetFade : sheetSettle);
    }
    const settle = () => placeSheet(surface, 0, reducedMotion() ? sheetFade : sheetSettle);

    // The header: it never scrolls, so any press there can drag (except its Back and Close buttons).
    function down(event) {
        if (pointer !== null || event.target.closest('button') || event.button !== 0) return;
        pointer = event.pointerId; begin(event.clientY, event.timeStamp);
        header.setPointerCapture(event.pointerId);
    }
    function move(event) { if (event.pointerId === pointer) drag(event.clientY, event.timeStamp); }
    function up(event) { if (event.pointerId !== pointer) return; pointer = null; finish(event.timeStamp); }
    function cancel(event) { if (event && event.pointerId !== pointer) return; pointer = null; settle(); }
    header.addEventListener('pointerdown', down);
    header.addEventListener('pointermove', move);
    header.addEventListener('pointerup', up);
    header.addEventListener('pointercancel', cancel);

    // Anywhere else on the sheet (designer, 19 November 2026: "I can only swipe down from the top"), as iOS and Material
    // sheets do. A downward drag moves the sheet only when what's under the finger is scrolled to its top; otherwise it
    // scrolls that first, and an upward drag always scrolls. Sideways swipes, text boxes and taps are left alone, and a
    // drag that began on a button doesn't also press it.
    let touch = null;
    const slop = 8;
    const scrollerOf = element => {
        for (let node = element; node && node !== surface; node = node.parentElement) {
            const style = getComputedStyle(node);
            if (/(auto|scroll)/.test(style.overflowY) && node.scrollHeight > node.clientHeight + 1) return node;
        }
        return null;
    };
    const ownGesture = element => element.closest('input, textarea, select, [contenteditable="true"], [data-sheet-no-drag]');
    const swallowClick = () => {
        const block = event => { event.preventDefault(); event.stopImmediatePropagation(); };
        surface.addEventListener('click', block, { capture: true, once: true });
        setTimeout(() => surface.removeEventListener('click', block, { capture: true }), 400);
    };
    function touchStart(event) {
        if (touch || pointer !== null || event.touches.length !== 1 || header.contains(event.target) || ownGesture(event.target)) return;
        const point = event.touches[0];
        touch = { id: point.identifier, x: point.clientX, y: point.clientY, scroller: scrollerOf(event.target), dragging: false };
    }
    function touchMove(event) {
        if (!touch) return;
        const point = [...event.changedTouches].find(item => item.identifier === touch.id);
        if (!point) return;
        if (!touch.dragging) {
            const dx = point.clientX - touch.x, dy = point.clientY - touch.y;
            if (Math.abs(dx) < slop && Math.abs(dy) < slop) return;
            // Sideways or upwards, or content that can still scroll up: not ours.
            if (Math.abs(dx) > Math.abs(dy) || dy < 0 || (touch.scroller && touch.scroller.scrollTop > 0)) { touch = null; return; }
            touch.dragging = true;
            begin(point.clientY, event.timeStamp);
        }
        event.preventDefault();
        drag(point.clientY, event.timeStamp);
    }
    function touchEnd(event) {
        if (!touch) return;
        const dragging = touch.dragging; touch = null;
        if (!dragging) return;
        swallowClick();
        finish(event.timeStamp);
    }
    function touchCancel() { if (touch?.dragging) settle(); touch = null; }
    surface.addEventListener('touchstart', touchStart, { passive: true });
    surface.addEventListener('touchmove', touchMove, { passive: false });
    surface.addEventListener('touchend', touchEnd);
    surface.addEventListener('touchcancel', touchCancel);
    surface.dataset.mobileSheetReady = 'true';
    // Disposing leaves the sheet where it is: it runs just before the closed sheet is removed.
    return { dispose() {
        delete surface.dataset.mobileSheetReady;
        pointer = null;
        sizes.disconnect();
        header.removeEventListener('pointerdown', down); header.removeEventListener('pointermove', move);
        header.removeEventListener('pointerup', up); header.removeEventListener('pointercancel', cancel);
        surface.removeEventListener('touchstart', touchStart); surface.removeEventListener('touchmove', touchMove);
        surface.removeEventListener('touchend', touchEnd); surface.removeEventListener('touchcancel', touchCancel);
        touch = null;
    }};
}
// Slides the sheet down from wherever it is (open, mid-entrance or mid-drag) as the dimming fades, then resolves.
// It stays off-screen until the page removes it, so it never flashes back.
export function closeSheet(surface) {
    if (surface.mobileSheetClosing) return surface.mobileSheetClosing;
    const reduce = reducedMotion();
    const duration = reduce ? sheetFade : sheetClose;
    const scrim = scrimOf(surface);
    return surface.mobileSheetClosing = new Promise(resolve => {
        let timer = 0;
        const done = () => { clearTimeout(timer); surface.removeEventListener('transitionend', end); resolve(); };
        const end = event => { if (event.target === surface) done(); };
        timer = setTimeout(done, duration + 80);
        surface.addEventListener('transitionend', end);
        if (reduce) { surface.style.transition = `opacity ${duration}ms ease`; surface.style.opacity = '0'; }
        else { surface.style.transition = `transform ${duration}ms ${sheetCurve}`; surface.style.transform = 'translateY(calc(100% + var(--ds-mobile-sheet-travel, 0px)))'; }
        if (scrim) { scrim.style.transition = `opacity ${duration}ms ${sheetCurve}`; scrim.style.opacity = '0'; }
    });
}

// ── Screens ── Switching tabs swaps the page at once, as iOS does (it's done dozens of times a day; the tab bar's
// lens and icon already answer the tap). Going one level deeper (a conversation, a page under More, Settings,
// Notifications) slides in from the right, and coming back slides the other way, however it was reached. Motion starts in the same frame the new screen is drawn: a DOM observer sees the route change before
// paint, instead of waiting for the page's after-render call, which arrived 1-7 frames late and made pages jump.
const pushIn = [{ opacity: .96, transform: 'translateX(32px)' }, { opacity: 1, transform: 'translateX(0)' }];
const popIn = [{ opacity: .96, transform: 'translateX(-20px)' }, { opacity: 1, transform: 'translateX(0)' }];
const pushTime = 240, popTime = 200;
const pressHold = 700;       // longest a tapped row stays shaded while its page loads
// Parts of a deeper page drawn outside the scrolling page that travel with it (the conversation's header and reply).
// The floating identity travels as one pill, not separate text/avatar layers.
const travellers = '.mobile-chat-header__profile, .mobile-reply-control, .mobile-reply';
const isThread = path => path.startsWith('/dashboard/inbox/thread');

export function bindNavigation(frame) {
    const scroll = frame.querySelector('[data-mobile-scroll]');
    const positions = new Map();
    const trail = [];
    let fromHistory = false;
    let current = '';
    let disposed = false;
    const moving = new Map();
    let journey = null;      // { frames, duration, started, moved }
    function cancelJourney() {
        journey = null;
        for (const element of moving.keys()) element.getAnimations().forEach(animation => animation.cancel());
        moving.clear();
    }
    function move(element, frames, duration, delay = 0) {
        if (!element) return;
        const reduce = reducedMotion();
        const generation = {};
        moving.set(element, generation);
        animate(element, reduce ? gentle : frames, reduce ? gentleTime : duration, reduce ? Math.max(delay, -gentleTime) : delay)
            .finally(() => { if (moving.get(element) === generation) moving.delete(element); });
    }
    const footer = frame.querySelector('.mobile-frame__footer');
    let footerHeight = 0;
    const header = frame.querySelector('.mobile-frame__header');
    const observer = new ResizeObserver(() => {
        if (footer) {
            // When the reply area grows (a quote, a photo strip, the replying card opening), what you were reading moves up
            // with it instead of slipping behind it (designer, 15 November 2026), as WhatsApp does.
            const before = footerHeight, now = footer.getBoundingClientRect().height;
            footerHeight = now;
            frame.style.setProperty('--ds-mobile-footer-height', `${now}px`);
            // Only under a conversation's reply area: elsewhere a page swapping its own bar back to the tab bar (Products'
            // Done) would scroll the list under the finger (designer, 23 November 2026: nothing jumps).
            if (before && now > before && scroll.closest('.mobile-frame--overlay-header')) scroll.scrollTop += now - before;
        }
        if (header) frame.style.setProperty('--ds-mobile-header-height', `${header.getBoundingClientRect().height}px`);
    });
    if (footer) observer.observe(footer);
    if (header) observer.observe(header);
    function save() { if (current) positions.set(current, scroll.scrollTop); }
    const workspace = () => current.slice(0, current.indexOf(':') + 1);
    const keyFor = (path, search) => workspace() + (isThread(path) ? path + search : path);
    // The tabs are the top level; every other app page is one level below. Learnt from the tab bar's own links, since
    // it is hidden in a conversation. Pages outside the app (developer tools) and unknown levels never slide.
    const roots = new Set();
    function learnRoots() {
        for (const link of frame.querySelectorAll?.('[data-mobile-dock] a[data-mobile-tab]') ?? [])
            roots.add(new URL(link.getAttribute('href'), location.href).pathname);
    }
    learnRoots();
    const depth = path => !path.startsWith('/dashboard') ? null : roots.has(path) ? 0 : roots.size || isThread(path) ? 1 : null;
    let tabTapped = -Infinity;   // when a tab was last tapped: a tab switch is never a slide, whatever the levels

    // The route as last drawn. Mutation callbacks run after the DOM changes and before the frame is painted.
    let drawnPath = location.pathname;
    let settling = null;
    function holdLatest() {
        if (!disposed && isThread(location.pathname) && frame.querySelector('.mobile-thread:not([data-mobile-conversation-ready="true"])')) scroll.scrollTop = scroll.scrollHeight;
        else { settling?.disconnect(); settling = null; }
    }
    function routeDrawn(records = []) {
        if (disposed) return;
        const path = location.pathname;
        // Blazor changes the address first and draws the page a moment later: wait for the page itself to be swapped
        // in (the scrolling area's own children change), not the old page re-drawing in the meantime.
        const swapped = records.some(record => record.target === scroll && (record.addedNodes.length || record.removedNodes.length));
        if (path !== drawnPath && swapped) {
            const from = drawnPath; drawnPath = path;
            const viaTab = performance.now() - tabTapped < 1500; tabTapped = -Infinity;
            cancelJourney();
            learnRoots();
            // Put the page back where it was left before it is seen (the thread keeps its own latest-message anchor).
            if (!isThread(path) && current) scroll.scrollTop = positions.get(keyFor(path, location.search)) ?? 0;
            const to = depth(path), back = depth(from);
            if (!viaTab && to !== null && back !== null && to > back) journey = { frames: pushIn, duration: pushTime };
            else if (!viaTab && to !== null && back !== null && to < back) journey = { frames: popIn, duration: popTime };
            if (journey) {
                journey.started = performance.now(); journey.moved = new Set([scroll]);
                move(scroll, journey.frames, journey.duration);
            }
        }
        // A conversation opens at its latest message. Until the thread's own scroll keeper is bound (mobile-inbox.js,
        // after render), hold it there as messages are drawn, so the slide never shows the oldest messages first.
        // Sizes settle a few frames later (the header and reply bar measure themselves), so sizes are watched too.
        const opening = isThread(path) && drawnPath === path && frame.querySelector('.mobile-thread:not([data-mobile-conversation-ready="true"])');
        if (opening) {
            scroll.scrollTop = scroll.scrollHeight;
            if (!settling) { settling = new ResizeObserver(holdLatest); settling.observe(scroll); settling.observe(opening); }
        }
        else if (settling) { settling.disconnect(); settling = null; }
        // The conversation's identity and reply can be drawn a moment after the page: they join the slide where it is.
        if (!journey) return;
        const elapsed = performance.now() - journey.started;
        if (elapsed >= journey.duration) { journey = null; return; }
        for (const element of frame.querySelectorAll?.(travellers) ?? []) {
            if (journey.moved.has(element)) continue;
            journey.moved.add(element);
            move(element, journey.frames, journey.duration, -elapsed);
        }
    }
    const routes = new MutationObserver(routeDrawn);
    routes.observe(frame, { childList: true, subtree: true });

    const dock = () => frame.querySelector?.('[data-mobile-dock]');
    // Picking a tab moves the lens and colour at once, before the new screen has rendered; the render then agrees.
    function pick(link, target) {
        const links = [...target.querySelectorAll('a[data-mobile-tab]')];
        const index = links.indexOf(link);
        if (index < 0) return;
        target.style.setProperty('--ds-mobile-selected-tab', String(index));
        for (const each of links) each.classList.toggle('is-selected', each === link);
    }
    // Capture before Blazor replaces the routed content, including browser Back.
    function click(event) {
        const target = dock();
        const tab = event.target.closest?.('[data-mobile-dock] a[data-mobile-tab]');
        if (tab && target?.dataset) pick(tab, target);
        tabTapped = tab ? performance.now() : -Infinity;
        const link = event.target.closest('a[href]');
        if (!link) return;
        save();
        // The tapped row keeps its pressed shade until the next page slides in (or briefly, if nothing opens), so the
        // wait between lifting your finger and the new page is never a moment with no answer.
        if (!tab && link.closest('[data-mobile-scroll]')) {
            link.dataset.mobilePressed = 'true';
            setTimeout(() => delete link.dataset.mobilePressed, pressHold);
        }
    }
    frame.addEventListener('click', click, true);
    function pop() { save(); fromHistory = true; }
    window.addEventListener('popstate', pop);
    return {
        show(key, focusHeading = false) {
            if (disposed) return;
            const changed = key !== current;
            const thread = key.includes(':/dashboard/inbox/thread');
            if (changed) {
                const earlier = fromHistory ? trail.lastIndexOf(key) : -1;
                if (earlier >= 0) trail.splice(earlier + 1);
                else { trail.push(key); if (trail.length > 100) trail.shift(); }
            }
            fromHistory = false;
            current = key;
            // Only a new key means the new page is drawn; a re-render while the address is already changing (tapping Back)
            // must not mark it drawn before the page swaps in, or its slide is skipped.
            if (changed) drawnPath = location.pathname;
            // Usually already done in the frame the page was drawn; this covers the first screen and workspace switches.
            if (changed && !thread) { const top = positions.get(key) ?? 0; if (scroll.scrollTop !== top) scroll.scrollTop = top; }
            if (focusHeading) {
                const heading = scroll.querySelector('h1');
                if (heading) { heading.setAttribute('tabindex', '-1'); heading.focus({ preventScroll: true }); }
            }
        },
        save,
        backTo(key) {
            if (trail.length < 2 || trail[trail.length - 2] !== key) return false;
            save(); window.history.back(); return true;
        },
        dispose() { disposed = true; cancelJourney(); observer.disconnect(); routes.disconnect(); settling?.disconnect(); frame.style.removeProperty('--ds-mobile-footer-height'); frame.style.removeProperty('--ds-mobile-header-height'); frame.removeEventListener('click', click, true); window.removeEventListener('popstate', pop); }
    };
}

// ── Photo viewer (phone) ── Pinch with two fingers to zoom in or out (up to 4x), around the point between them, or
// double-tap to zoom to 2.5x on that spot (double-tap again to go back); once zoomed, one finger moves the photo, which resists at its edges and settles back inside them. At its normal size,
// drag it up or down and it follows the finger, shrinking a little as the page behind shows through (as Photos and
// WhatsApp do); let go far enough, or flick, and it carries on out, otherwise it springs back. Close, Back and Escape
// fade it out.
const viewerOut = 200;         // carrying on out after a swipe
const viewerFade = 150;        // Close / Back / Escape: faster than the 200ms entrance
const viewerSettle = 280;      // springing back, or settling a zoom inside its limits
const viewerSlop = 8;          // px before a touch counts as a drag (a tap on the space around still closes)
const viewerFar = 100;         // px of travel that closes on release
const zoomMax = 4;
const zoomTap = 2.5;           // a double-tap's zoom
const doubleTap = 300;         // ms between the two taps
const doubleTapReach = 40;     // px between the two taps
const viewerParts = root => ({
    image: root.querySelector('.ds-media-viewer__image'),
    backdrop: root.querySelector('.ds-media-viewer__backdrop'),
    bar: root.querySelector('.ds-media-viewer__bar'),
});
function paintPhoto(image, x, y, scale, duration) {
    if (!image) return;
    image.style.transition = duration ? `transform ${duration}ms ${sheetCurve}` : 'none';
    image.style.transform = x || y || scale !== 1 ? `translate(${x}px, ${y}px) scale(${scale})` : '';
}
// The swipe to close: the photo follows and shrinks; the background and top bar fade with the distance.
function placeViewer(root, x, y, duration) {
    const { image, backdrop, bar } = viewerParts(root);
    const progress = Math.min(1, Math.abs(y) / ((root.clientHeight || 1) * .5));
    paintPhoto(image, x, y, 1 - progress * .25, duration);
    for (const layer of [backdrop, bar]) {
        if (!layer) continue;
        layer.style.transition = duration ? `opacity ${duration}ms ${sheetCurve}` : 'none';
        layer.style.opacity = String(1 - progress);
    }
}
// Past a limit, movement shrinks the further it goes (friction, not a hard stop).
const beyond = (value, low, high, give) => value < low ? low - (low - value) * give : value > high ? high + (value - high) * give : value;

export function bindViewer(root, dotnet) {
    const stage = root.querySelector('.ds-media-viewer__stage');
    const points = new Map();                  // fingers on the photo: pointerId -> { x, y }
    let view = { x: 0, y: 0, scale: 1 };       // the photo's pan and zoom
    let gesture = null, samples = [], swallow = false, lastTap = null;
    const photo = () => viewerParts(root).image;
    // The photo's untransformed size and centre, and the stage it must cover when zoomed.
    function measure() {
        const box = photo().getBoundingClientRect();
        const width = box.width / view.scale, height = box.height / view.scale;
        return { width, height, cx: box.left + box.width / 2 - view.x, cy: box.top + box.height / 2 - view.y, stage: stage.getBoundingClientRect() };
    }
    // How far the photo may move at a zoom: never leaving a gap at an edge it is wide/tall enough to cover.
    function limits(scale, box) {
        const axis = (centre, half, low, high) => {
            const min = high - centre - half, max = low - centre + half;
            return min > max ? [0, 0] : [min, max];
        };
        return { x: axis(box.cx, box.width * scale / 2, box.stage.left, box.stage.right), y: axis(box.cy, box.height * scale / 2, box.stage.top, box.stage.bottom) };
    }
    const between = () => { const [a, b] = [...points.values()]; return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2, distance: Math.hypot(a.x - b.x, a.y - b.y) || 1 }; };
    function startPinch() {
        const box = measure(), centre = between();
        gesture = { kind: 'pinch', box, start: { ...view }, centre, distance: centre.distance };
    }
    function startOne(point) {
        gesture = { kind: view.scale > 1.01 ? 'pan-pending' : 'pending', x: point.x, y: point.y, start: { ...view }, box: measure() };
        samples = [{ y: point.y, t: performance.now() }];
    }
    function down(event) {
        if (event.button !== 0 || root.mobileViewerClosing) return;
        if (points.size === 0) photo()?.getAnimations().forEach(animation => animation.cancel());   // the opening hands over to the finger
        points.set(event.pointerId, { x: event.clientX, y: event.clientY });
        stage.setPointerCapture?.(event.pointerId);
        if (points.size === 2) {
            if (gesture?.kind === 'dismiss') placeViewer(root, 0, 0, 0);
            startPinch();
        }
        else if (points.size === 1) startOne(points.get(event.pointerId));
    }
    function move(event) {
        if (!points.has(event.pointerId)) return;
        points.set(event.pointerId, { x: event.clientX, y: event.clientY });
        if (!gesture) return;
        if (gesture.kind === 'pinch' && points.size >= 2) {
            const now = between();
            const raw = gesture.start.scale * now.distance / gesture.distance;
            const scale = beyond(raw, 1, zoomMax, .4);
            // Keep the point that was between the fingers under them as they move and spread.
            const px = (gesture.centre.x - gesture.box.cx - gesture.start.x) / gesture.start.scale;
            const py = (gesture.centre.y - gesture.box.cy - gesture.start.y) / gesture.start.scale;
            view = { x: now.x - gesture.box.cx - px * scale, y: now.y - gesture.box.cy - py * scale, scale };
            paintPhoto(photo(), view.x, view.y, view.scale, 0);
            return;
        }
        const dx = event.clientX - gesture.x, dy = event.clientY - gesture.y;
        if (gesture.kind === 'pending' || gesture.kind === 'pan-pending') {
            if (Math.hypot(dx, dy) < viewerSlop) return;
            if (gesture.kind === 'pan-pending') gesture.kind = 'pan';
            else if (Math.abs(dy) >= Math.abs(dx)) gesture.kind = 'dismiss';
            else { gesture = null; return; }
        }
        if (gesture.kind === 'pan') {
            const range = limits(view.scale, gesture.box);
            view = { scale: view.scale, x: beyond(gesture.start.x + dx, ...range.x, .35), y: beyond(gesture.start.y + dy, ...range.y, .35) };
            paintPhoto(photo(), view.x, view.y, view.scale, 0);
        }
        else if (gesture.kind === 'dismiss') {
            samples.push({ y: event.clientY, t: performance.now() });
            while (samples.length > 2 && performance.now() - samples[0].t > 100) samples.shift();
            gesture.dx = dx; gesture.dy = dy;
            placeViewer(root, dx, dy, 0);
        }
    }
    // Back inside the limits: no smaller than its normal size, no bigger than 4x, no gap at the edges.
    function settle() {
        const scale = Math.min(zoomMax, Math.max(1, view.scale));
        if (scale <= 1.01) view = { x: 0, y: 0, scale: 1 };
        else {
            const box = measure();
            // Re-centre around the same middle point if the zoom changes while settling.
            const ratio = scale / view.scale;
            const centre = { x: box.stage.left + box.stage.width / 2, y: box.stage.top + box.stage.height / 2 };
            const x = centre.x - box.cx - (centre.x - box.cx - view.x) * ratio, y = centre.y - box.cy - (centre.y - box.cy - view.y) * ratio;
            const range = limits(scale, box);
            view = { scale, x: Math.min(range.x[1], Math.max(range.x[0], x)), y: Math.min(range.y[1], Math.max(range.y[0], y)) };
        }
        paintPhoto(photo(), view.x, view.y, view.scale, reducedMotion() ? viewerFade : viewerSettle);
    }
    // A double-tap on the photo zooms to 2.5x keeping that spot under the finger, or back to its normal size.
    function zoomAt(point) {
        if (view.scale > 1.01) view = { x: 0, y: 0, scale: 1 };
        else {
            const box = measure();
            const px = (point.x - box.cx - view.x) / view.scale, py = (point.y - box.cy - view.y) / view.scale;
            const range = limits(zoomTap, box);
            const x = point.x - box.cx - px * zoomTap, y = point.y - box.cy - py * zoomTap;
            view = { scale: zoomTap, x: Math.min(range.x[1], Math.max(range.x[0], x)), y: Math.min(range.y[1], Math.max(range.y[0], y)) };
        }
        paintPhoto(photo(), view.x, view.y, view.scale, reducedMotion() ? viewerFade : viewerSettle);
    }
    function tapped(event) {
        const box = photo()?.getBoundingClientRect();
        const at = { x: event.clientX, y: event.clientY, t: performance.now() };
        if (!box || at.x < box.left || at.x > box.right || at.y < box.top || at.y > box.bottom) { lastTap = null; return; }
        if (lastTap && at.t - lastTap.t < doubleTap && Math.hypot(at.x - lastTap.x, at.y - lastTap.y) < doubleTapReach) {
            lastTap = null; zoomAt(at);
        }
        else lastTap = at;
    }
    function up(event) {
        if (!points.delete(event.pointerId) || !gesture) return;
        const done = gesture;
        if ((done.kind === 'pending' || done.kind === 'pan-pending') && points.size === 0) { gesture = null; tapped(event); return; }
        if (done.kind !== 'pending' && done.kind !== 'pan-pending') swallow = true;   // a gesture is not a tap on the space around
        if (done.kind === 'pinch') {
            // One finger left: it carries on moving a zoomed photo; otherwise the zoom settles.
            if (points.size === 1 && view.scale > 1.01) { startOne([...points.values()][0]); gesture.kind = 'pan'; }
            else { gesture = null; settle(); }
            return;
        }
        if (points.size) return;
        gesture = null;
        if (done.kind === 'pan') { settle(); return; }
        if (done.kind !== 'dismiss') return;
        const recent = samples.filter(sample => performance.now() - sample.t <= 100);
        const velocity = recent.length > 1 ? (recent.at(-1).y - recent[0].y) / Math.max(1, recent.at(-1).t - recent[0].t) : 0;
        const travel = done.dy ?? 0;
        const flung = Math.abs(velocity) > flick && Math.sign(velocity) === Math.sign(travel);
        if (Math.abs(travel) > viewerFar || flung) {
            closeViewer(root, Math.sign(travel) || 1);
            dotnet.invokeMethodAsync('OnSwipeCloseAsync');
        }
        else placeViewer(root, 0, 0, reducedMotion() ? viewerFade : viewerSettle);
    }
    function cancel(event) {
        if (!points.delete(event.pointerId) || points.size) return;
        const kind = gesture?.kind; gesture = null;
        if (kind === 'dismiss') placeViewer(root, 0, 0, reducedMotion() ? viewerFade : viewerSettle);
        else if (kind === 'pan' || kind === 'pinch') settle();
    }
    function click(event) {
        if (!swallow) return;
        swallow = false;
        event.stopPropagation();
    }
    stage.addEventListener('pointerdown', down);
    stage.addEventListener('pointermove', move);
    stage.addEventListener('pointerup', up);
    stage.addEventListener('pointercancel', cancel);
    stage.addEventListener('click', click, true);
    root.dataset.mobileViewerReady = 'true';
    // Disposing leaves the viewer where it is: it runs as the closed viewer is removed.
    return { dispose() {
        delete root.dataset.mobileViewerReady;
        stage.removeEventListener('pointerdown', down); stage.removeEventListener('pointermove', move);
        stage.removeEventListener('pointerup', up); stage.removeEventListener('pointercancel', cancel);
        stage.removeEventListener('click', click, true);
    }};
}
// Fades the viewer out; after a swipe the photo also carries on in the direction it was thrown. Resolves when done,
// and the viewer stays hidden until it is removed.
export function closeViewer(root, direction = 0) {
    if (root.mobileViewerClosing) return root.mobileViewerClosing;
    const reduce = reducedMotion();
    const { image, backdrop, bar } = viewerParts(root);
    const duration = direction && !reduce ? viewerOut : viewerFade;
    return root.mobileViewerClosing = new Promise(resolve => {
        let timer = 0;
        const done = () => { clearTimeout(timer); root.removeEventListener('transitionend', end); resolve(); };
        const end = event => { if (event.target === root) done(); };
        timer = setTimeout(done, duration + 80);
        root.addEventListener('transitionend', end);
        // The opening animation (CSS, held at its end) would otherwise pin the opacity and swallow the fade.
        for (const element of [root, image]) element?.getAnimations().forEach(animation => animation.cancel());
        getComputedStyle(root).opacity;   // fade from what is on screen
        if (image && direction && !reduce) {
            const current = getComputedStyle(image).transform;
            const matrix = current && current !== 'none' ? new DOMMatrixReadOnly(current) : null;
            image.style.transition = `transform ${duration}ms ${sheetCurve}`;
            image.style.transform = `translate(${matrix?.m41 ?? 0}px, ${direction * (root.clientHeight || 800)}px) scale(${matrix?.a ?? 1})`;
        }
        else if (image && !reduce) {
            image.style.transition = `transform ${duration}ms ease`;
            image.style.transform = 'scale(.97)';
        }
        for (const layer of [backdrop, bar]) if (layer) { layer.style.transition = `opacity ${duration}ms ease`; layer.style.opacity = '0'; }
        root.style.transition = `opacity ${duration}ms ease`;
        root.style.opacity = '0';
    });
}
// Brings a viewer back that was opened again while it was leaving.
export function resetViewer(root) {
    delete root.mobileViewerClosing;
    const { image, backdrop, bar } = viewerParts(root);
    for (const element of [root, image, backdrop, bar]) element && ['transition', 'transform', 'opacity'].forEach(key => element.style.removeProperty(key));
}
