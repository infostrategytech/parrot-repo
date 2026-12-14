import { reducedMotion, gentle, gentleTime } from './mobile-navigation.js';

// A new message (one you send, or one that arrives) rises a little from its own corner as it fades in, so sending
// feels answered. Only messages added at the end once the conversation is open: never on opening it or when older
// messages load above. Transform and opacity only; a 40ms step if several land together (motion review, step 3).
const arrival = [{ opacity: 0, transform: 'translateY(8px) scale(.96)' }, { opacity: 1, transform: 'none' }];
const arrivalTime = 220, arrivalStep = 40;
const arrivalEase = 'cubic-bezier(0.23, 1, 0.32, 1)';
function arrive(messages) {
    const reduce = reducedMotion();
    messages.forEach((message, index) => {
        message.style.transformOrigin = message.classList.contains('mobile-message--own') ? 'bottom right' : 'bottom left';
        message.animate(reduce ? gentle : arrival, { duration: reduce ? gentleTime : arrivalTime, easing: arrivalEase, delay: index * arrivalStep, fill: 'backwards' });
    });
}

// A single scroll owner. Pin the latest message only while already at the end;
// opening a thread and sending intentionally jump to the latest. No scroll loop or animated layout.
export function bindThread(timeline, dotnet = null) {
    const scroll = timeline.closest('[data-mobile-scroll]');
    let disposed = false, stick = true, touching = false, frame = 0, savedAnchor;
    const latest = () => {
        if (disposed) return;
        scroll.scrollTop = scroll.scrollHeight;
        stick = true;
    };
    const changed = () => {
        if (!stick || touching || disposed) return;
        cancelAnimationFrame(frame);
        frame = requestAnimationFrame(latest);
    };
    const onScroll = () => { stick = scroll.scrollHeight - scroll.clientHeight - scroll.scrollTop < 80; };
    // A finger on the chat holds it still while it's down (nothing moves under the thumb); where it comes to rest decides
    // the rest: at the end, new messages keep showing; scrolled up to read, it stays put. A tap that doesn't scroll no
    // longer stops it following (designer, 1 December 2026: new messages had to be scrolled to).
    const onReadingGesture = () => { cancelAnimationFrame(frame); };
    const onTouchStart = () => { touching = true; cancelAnimationFrame(frame); };
    const onTouchEnd = () => { touching = false; onScroll(); changed(); };
    const observer = new ResizeObserver(changed);
    observer.observe(scroll); observer.observe(timeline);
    const arrivals = new MutationObserver(records => {
        if (disposed) return;
        const added = new Set(records.flatMap(record => [...record.addedNodes]));
        const all = [...timeline.querySelectorAll(':scope > .mobile-message')];
        const fresh = [];
        for (let index = all.length - 1; index >= 0 && added.has(all[index]); index--) fresh.unshift(all[index]);
        if (fresh.length) arrive(fresh);
    });
    arrivals.observe(timeline, { childList: true });
    // Long-press a message (450ms, as iMessage) for its actions: add a note about it, copy its text. Moving the finger
    // (a scroll) or lifting early cancels; the bubble dips slightly while held.
    let hold = 0, held = null, startX = 0, startY = 0, swipe = null;
    // On touch, releasing a long-press can synthesize a click on the newly opened popover's backdrop.
    // Ignore only that gesture's click. A new pointerdown immediately restores deliberate menu taps.
    let ghostTimer = 0;
    const clearGhostClick = () => {
        clearTimeout(ghostTimer); ghostTimer = 0;
        globalThis.document?.removeEventListener('click', blockGhostClick, true);
        globalThis.document?.removeEventListener('pointerdown', clearGhostClick, true);
    };
    const blockGhostClick = event => { event.preventDefault(); event.stopImmediatePropagation(); clearGhostClick(); };
    const guardGhostClick = () => {
        clearGhostClick();
        globalThis.document?.addEventListener('click', blockGhostClick, true);
        globalThis.document?.addEventListener('pointerdown', clearGhostClick, true);
        ghostTimer = setTimeout(clearGhostClick, 1500);
    };
    const settles = new Set();
    const settle = () => {
        const current = swipe; swipe = null;
        if (!current?.active) return;
        current.message.style?.removeProperty('--ds-mobile-reply-reveal');
        const transform = current.bubble.style.transform;
        current.bubble.style.transform = '';
        if (current.bubble.animate) {
            const motion = current.bubble.animate([{ transform }, { transform: 'none' }], { duration: reducedMotion() ? 120 : 180, easing: arrivalEase });
            settles.add(motion); motion.finished?.catch(() => {}).finally(() => settles.delete(motion));
        }
    };
    const holdCancel = () => { clearTimeout(hold); hold = 0; held?.classList.remove('is-held'); held = null; };
    const holdStart = event => {
        settle(); holdCancel();
        const bubble = dotnet && event.target.closest?.('.mobile-message__bubble');
        const message = bubble?.closest('[data-message-id]');
        if (!message) return;
        // A voice note's bars are its slider: a drag along them moves through the note, not the bubble (designer,
        // 14 December 2026, as WhatsApp's); holding them still opens the message's actions.
        const onSlider = !!event.target.closest('[role="slider"]');
        // A swipe can start anywhere on the bubble, its play button or photo too, as WhatsApp's (designer, 7 December
        // 2026: a voice message couldn't be swiped from its play button). Holding a button stays the button's.
        const onControl = !!event.target.closest('button, a');
        startX = event.clientX; startY = event.clientY;
        // Leave the OS edge-back area alone. Scroll retains ownership until horizontal intent is clear.
        if (!onSlider && message.dataset.canReply !== 'false' && event.isPrimary !== false && startX > 24 && startX < (globalThis.innerWidth ?? Infinity) - 24) swipe = { bubble, message, id: event.pointerId, at: event.timeStamp || Date.now(), dx: 0, active: false };
        if (onControl) return;
        held = bubble;
        hold = setTimeout(() => { swipe = null; guardGhostClick(); bubble.classList.add('is-held'); navigator.vibrate?.(10); dotnet.invokeMethodAsync('MessageHeld', message.dataset.messageId); setTimeout(holdCancel, 200); }, 450);
    };
    const holdMove = event => {
        const dx = event.clientX - startX, dy = event.clientY - startY;
        if (hold && Math.hypot(dx, dy) > 8) holdCancel();
        if (!swipe || swipe.id !== event.pointerId) return;
        if (!swipe.active) {
            if (Math.abs(dy) > 8 && Math.abs(dy) >= Math.abs(dx)) { swipe = null; return; }
            if (dx < 10 || dx < Math.abs(dy) * 1.4) return;
            swipe.active = true; swipe.bubble.setPointerCapture?.(event.pointerId);
        }
        event.preventDefault();
        swipe.dx = Math.min(80, Math.max(0, dx));
        swipe.bubble.style.transform = `translateX(${swipe.dx}px)`;
        swipe.message.style?.setProperty('--ds-mobile-reply-reveal', String(Math.min(1, swipe.dx / 48)));
    };
    const holdEnd = event => {
        const current = swipe;
        const elapsed = current ? Math.max(1, (event.timeStamp || Date.now()) - current.at) : 1;
        const reply = current?.active && (current.dx >= 48 || current.dx >= 24 && current.dx / elapsed > .45);
        settle(); holdCancel();
        // A swipe that moved the bubble isn't a tap on what it started on (play, a photo).
        if (current?.active) guardGhostClick();
        if (reply) { navigator.vibrate?.(8); dotnet.invokeMethodAsync('MessageReplyRequested', current.message.dataset.messageId); }
    };
    const cancelGesture = () => { settle(); holdCancel(); };
    const noMenu = event => { if (event.target.closest?.('.mobile-message__bubble')) event.preventDefault(); };
    timeline.addEventListener('pointerdown', holdStart);
    timeline.addEventListener('pointermove', holdMove);
    timeline.addEventListener('pointerup', holdEnd);
    timeline.addEventListener('pointercancel', cancelGesture);
    timeline.addEventListener('contextmenu', noMenu);
    scroll.addEventListener('scroll', onScroll, { passive: true });
    scroll.addEventListener('wheel', onReadingGesture, { passive: true });
    scroll.addEventListener('touchstart', onTouchStart, { passive: true });
    scroll.addEventListener('touchend', onTouchEnd, { passive: true });
    scroll.addEventListener('touchcancel', onTouchEnd, { passive: true });
    changed();
    timeline.dataset.mobileConversationReady = 'true';
    if (timeline.dispatchEvent) timeline.dispatchEvent(new CustomEvent('mobile-conversation-ready', { bubbles: true }));
    return {
        latest,
        isFollowing: () => stick && !disposed,
        jumpTo(id) {
            const message = [...timeline.querySelectorAll('[data-message-id]')].find(el => el.dataset.messageId === id);
            if (!message || disposed) return false;
            stick = false; cancelAnimationFrame(frame);
            const top = message.getBoundingClientRect().top - scroll.getBoundingClientRect().top;
            // Glide to the quoted message, then let a soft brand glow around it fade, so the eye lands on it without the
            // message blinking (designer, 15 November 2026).
            const reduce = reducedMotion();
            scroll.scrollTo?.({ top: scroll.scrollTop + top - scroll.clientHeight * .3, behavior: reduce ? 'auto' : 'smooth' }) ?? (scroll.scrollTop += top - scroll.clientHeight * .3);
            const glow = 'color-mix(in srgb, var(--colors-brand-primary) 35%, transparent)';
            message.querySelector('.mobile-message__bubble')?.animate([{ boxShadow: `0 0 0 6px ${glow}` }, { boxShadow: '0 0 0 0 transparent' }],
                { duration: reduce ? 400 : 1100, delay: reduce ? 0 : 280, easing: 'ease-out', fill: 'backwards' });
            return true;
        },
        anchor() {
            delete timeline.dataset.inboxAnchorRestored;
            stick = false;
            cancelAnimationFrame(frame);
            const edge = scroll.getBoundingClientRect?.().top ?? 0;
            const message = [...(timeline.querySelectorAll?.('[data-message-id]') ?? [])].find(el => el.getBoundingClientRect().bottom >= edge);
            return savedAnchor = { id: message?.dataset.messageId ?? null, y: message?.getBoundingClientRect().top ?? 0, height: scroll.scrollHeight, top: scroll.scrollTop };
        },
        restoreAnchor(before = savedAnchor) {
            if (!before) return;
            stick = false;
            cancelAnimationFrame(frame);
            const message = [...(timeline.querySelectorAll?.('[data-message-id]') ?? [])].find(el => el.dataset.messageId === before.id);
            if (message) scroll.scrollTop += message.getBoundingClientRect().top - before.y;
            else scroll.scrollTop = before.top + scroll.scrollHeight - before.height;
            timeline.dataset.inboxAnchorRestored = 'true';
            savedAnchor = undefined;
        },
        dispose() { disposed = true; clearGhostClick(); cancelGesture(); settles.forEach(motion => motion.cancel?.()); settles.clear(); ['pointerdown', 'pointermove', 'pointerup', 'pointercancel', 'contextmenu'].forEach((type, i) => timeline.removeEventListener(type, [holdStart, holdMove, holdEnd, cancelGesture, noMenu][i])); delete timeline.dataset.mobileConversationReady; cancelAnimationFrame(frame); observer.disconnect(); arrivals.disconnect(); scroll.removeEventListener('scroll', onScroll); scroll.removeEventListener('wheel', onReadingGesture); scroll.removeEventListener('touchstart', onTouchStart); scroll.removeEventListener('touchend', onTouchEnd); scroll.removeEventListener('touchcancel', onTouchEnd); }
    };
}

// Copies a message's text from its long-press actions (the menu replaces text selection on bubbles).
export async function copyText(text) {
    try { await navigator.clipboard.writeText(text); return true; } catch { return false; }
}
// Android 13 and later show their own preview of what was copied, so the app says nothing more (Android's guidance;
// designer, 22 November 2026). Older Android and iPhone show nothing, so the app confirms it.
export function systemConfirmsCopy() {
    const version = /Android (\d+)/.exec(navigator.userAgent);
    return !!version && Number(version[1]) >= 13;
}
// Directions to a task's address, in a new tab: only Google Maps' own links (TaskDirections.cs).
export function openMap(url) {
    const parsed = new URL(url);
    if (parsed.protocol !== 'https:' || parsed.username || parsed.password || parsed.hostname !== 'www.google.com' || !parsed.pathname.startsWith('/maps/')) return false;
    const opened = window.open('about:blank', '_blank');
    if (!opened) return false;
    opened.opener = null; opened.location.replace(parsed.href); return true;
}
export function openPlatform(url) {
    const parsed = new URL(url);
    if (parsed.protocol !== 'https:' || parsed.username || parsed.password || !['wa.me','www.instagram.com','www.facebook.com','business.facebook.com','www.tiktok.com'].includes(parsed.hostname)) return false;
    const opened = window.open('about:blank', '_blank');
    if (!opened) return false;
    opened.opener = null; opened.location.replace(parsed.href); return true;
}

// Long-press a conversation in the list (450ms, as on a message) for its actions: pin it, mark it unread
// (designer, 16 November 2026). Moving the finger (a scroll) or lifting early cancels and the tap opens the chat as
// usual; after a hold, the release's click is swallowed so the chat doesn't open under the menu. The Tasks list holds its
// rows the same way (designer, 19 November 2026), calling its own method.
export function bindQueue(list, dotnet, method = 'ConversationHeld') {
    let hold = 0, held = null, startX = 0, startY = 0, ghost = 0;
    const clearGhost = () => { clearTimeout(ghost); ghost = 0; document.removeEventListener('click', blockGhost, true); document.removeEventListener('pointerdown', clearGhost, true); };
    const blockGhost = event => { event.preventDefault(); event.stopImmediatePropagation(); clearGhost(); };
    const cancel = () => { clearTimeout(hold); hold = 0; held?.classList.remove('is-held'); held = null; };
    const start = event => {
        cancel();
        const row = event.target.closest?.('[data-queue-key]');
        // A control of its own inside the row (a task's status) keeps its press; no long-press menu from it.
        if (event.target.closest?.('[data-queue-ignore]')) return;
        if (!row || event.isPrimary === false || event.button > 0) return;
        startX = event.clientX; startY = event.clientY; held = row;
        hold = setTimeout(() => {
            clearGhost(); document.addEventListener('click', blockGhost, true); document.addEventListener('pointerdown', clearGhost, true); ghost = setTimeout(clearGhost, 1500);
            row.classList.add('is-held'); navigator.vibrate?.(10); dotnet.invokeMethodAsync(method, row.dataset.queueKey); setTimeout(cancel, 200);
        }, 450);
    };
    const move = event => { if (hold && Math.hypot(event.clientX - startX, event.clientY - startY) > 8) cancel(); };
    const noMenu = event => { if (event.target.closest?.('[data-queue-key]')) event.preventDefault(); };
    list.addEventListener('pointerdown', start);
    list.addEventListener('pointermove', move);
    list.addEventListener('pointerup', cancel);
    list.addEventListener('pointercancel', cancel);
    list.addEventListener('contextmenu', noMenu);
    return {
        dispose() {
            cancel(); clearGhost();
            ['pointerdown', 'pointermove', 'pointerup', 'pointercancel', 'contextmenu'].forEach((type, i) => list.removeEventListener(type, [start, move, cancel, cancel, noMenu][i]));
        }
    };
}
