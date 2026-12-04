// Swiping a tabbed list sideways moves to the next or previous tab (designer, 23 November 2026), as the Play Store and
// WhatsApp do. The list follows the finger 1:1; let go past a third of the width, or with a flick, and it carries on
// out while the next tab's list comes in from the other side. At the first or last tab it resists and springs back.
// Only a clearly sideways drag is taken: scrolling, the system back swipe at the screen's edges, text boxes and
// anything that scrolls sideways itself are left alone. Reduce motion swaps the lists with a short fade, no travel.
import { reducedMotion, gentle, gentleTime } from './mobile-navigation.js';

const slop = 10;             // px before a drag counts as one
const sideways = 1.2;        // how much more sideways than up or down it must be
const edge = 24;             // px at each screen edge left to Android's back gesture
const flick = 0.35;          // px per ms: a flick switches however short the drag
const share = 0.3;           // of the width: a slow drag past this switches
const exitTime = 160;        // out faster than in (Emil Kowalski)
const enterTime = 240;
const settleTime = 300;
const enterFrom = 0.25;      // the new list starts a quarter of the width away
const ease = 'cubic-bezier(0.23, 1, 0.32, 1)';
const resist = (distance, width) => (width * distance) / (width + distance * 2.5);

export function bindTabSwipe(root, dotnet, state) {
    let current = { ...state };
    // The whole page takes the swipe, so a short list (or none) can still be swiped; only the list moves.
    const area = root.closest('section') ?? root;
    let touch = null, busy = false;
    const width = () => root.getBoundingClientRect().width || innerWidth;
    const place = (x, time = 0, opacity = 1) => {
        root.style.transition = time ? `transform ${time}ms ${ease}, opacity ${time}ms ${ease}` : 'none';
        root.style.transform = x ? `translate3d(${x}px, 0, 0)` : '';
        root.style.opacity = opacity === 1 ? '' : String(opacity);
    };
    const fade = x => 1 - Math.min(Math.abs(x) / width(), 1) * 0.35;
    const ownGesture = element => element.closest('input, textarea, select, [contenteditable="true"], [data-tab-swipe-ignore]');
    const scrollsSideways = element => {
        for (let node = element; node && node !== area; node = node.parentElement) {
            const style = getComputedStyle(node);
            if (/(auto|scroll)/.test(style.overflowX) && node.scrollWidth > node.clientWidth + 1) return true;
        }
        return false;
    };
    const swallowClick = () => {
        const block = event => { event.preventDefault(); event.stopImmediatePropagation(); };
        area.addEventListener('click', block, { capture: true, once: true });
        setTimeout(() => area.removeEventListener('click', block, { capture: true }), 400);
    };

    function start(event) {
        if (touch || busy || current.disabled || current.count < 2 || event.touches.length !== 1) return;
        const point = event.touches[0];
        if (point.clientX < edge || point.clientX > innerWidth - edge || ownGesture(event.target) || scrollsSideways(event.target)) return;
        touch = { id: point.identifier, x: point.clientX, y: point.clientY, dx: 0, dragging: false, samples: [] };
    }
    function move(event) {
        if (!touch) return;
        const point = [...event.changedTouches].find(item => item.identifier === touch.id);
        if (!point) return;
        const dx = point.clientX - touch.x, dy = point.clientY - touch.y;
        if (!touch.dragging) {
            if (Math.abs(dx) < slop && Math.abs(dy) < slop) return;
            if (Math.abs(dx) < Math.abs(dy) * sideways) { touch = null; return; }   // a scroll: not ours
            touch.dragging = true;
            touch.x = point.clientX;                                              // no jump by the slop
            root.dataset.tabSwiping = 'true';
        }
        event.preventDefault();
        const raw = point.clientX - touch.x;
        // Past the first or last tab there's nothing to come in: it resists.
        const blocked = (raw > 0 && current.index === 0) || (raw < 0 && current.index === current.count - 1);
        touch.dx = blocked ? Math.sign(raw) * resist(Math.abs(raw), width()) : raw;
        touch.samples.push({ x: point.clientX, t: event.timeStamp });
        while (touch.samples.length > 2 && event.timeStamp - touch.samples[0].t > 100) touch.samples.shift();
        if (reducedMotion()) return;
        place(touch.dx, 0, fade(touch.dx));
    }
    async function end(event) {
        if (!touch) return;
        const { dragging, dx, samples } = touch; touch = null;
        if (!dragging) return;
        delete root.dataset.tabSwiping;
        swallowClick();
        const recent = samples.filter(sample => event.timeStamp - sample.t <= 100);
        const velocity = recent.length > 1 ? (recent.at(-1).x - recent[0].x) / Math.max(1, recent.at(-1).t - recent[0].t) : 0;
        const direction = dx < 0 ? 1 : -1;                                    // to the left: the next tab
        const next = current.index + direction;
        const far = Math.abs(dx) > width() * share || (Math.sign(velocity) === Math.sign(dx) && Math.abs(velocity) > flick);
        if (dx === 0 || !far || next < 0 || next >= current.count) { place(0, reducedMotion() ? gentleTime : settleTime); return; }
        busy = true;
        const reduce = reducedMotion();
        // Out the way it was going, then the page shows the next tab, which comes in from the other side.
        place(reduce ? 0 : -direction * width() * 0.5, reduce ? gentleTime / 2 : exitTime, 0);
        await new Promise(resolve => setTimeout(resolve, reduce ? gentleTime / 2 : exitTime));
        root.dataset.tabSwipeEnter = String(direction);
        try { await dotnet.invokeMethodAsync('SwipedAsync', next); }
        catch { place(0); busy = false; delete root.dataset.tabSwipeEnter; }
    }
    function cancel() {
        if (touch?.dragging) { delete root.dataset.tabSwiping; place(0, settleTime); }
        touch = null;
    }
    area.addEventListener('touchstart', start, { passive: true });
    area.addEventListener('touchmove', move, { passive: false });
    area.addEventListener('touchend', end);
    area.addEventListener('touchcancel', cancel);

    return {
        // The page has drawn the new tab: it comes in from the side the finger came from.
        update(state) {
            current = { ...state };
            const direction = Number(root.dataset.tabSwipeEnter || 0);
            if (!direction) return;
            delete root.dataset.tabSwipeEnter;
            keepTabInView(root);
            if (reducedMotion()) {
                place(0);
                root.animate(gentle, { duration: gentleTime, easing: ease }).finished.catch(() => {}).finally(() => { busy = false; });
                return;
            }
            place(direction * width() * enterFrom, 0, 0.6);
            requestAnimationFrame(() => requestAnimationFrame(() => {
                place(0, enterTime);
                setTimeout(() => { root.style.transition = ''; busy = false; }, enterTime);
            }));
        },
        dispose() {
            area.removeEventListener('touchstart', start);
            area.removeEventListener('touchmove', move);
            area.removeEventListener('touchend', end);
            area.removeEventListener('touchcancel', cancel);
            place(0);
        },
    };
}

// The chosen tab scrolls into the tab row's view, sideways only: the page itself never moves.
function keepTabInView(root) {
    const row = root.closest('section')?.querySelector('.mobile-scope');
    const tab = row?.querySelector('.ds-tab.is-active');
    if (!row || !tab) return;
    const rowBox = row.getBoundingClientRect(), tabBox = tab.getBoundingClientRect();
    const pad = 16;
    if (tabBox.left < rowBox.left + pad) row.scrollBy({ left: tabBox.left - rowBox.left - pad, behavior: reducedMotion() ? 'auto' : 'smooth' });
    else if (tabBox.right > rowBox.right - pad) row.scrollBy({ left: tabBox.right - rowBox.right + pad, behavior: reducedMotion() ? 'auto' : 'smooth' });
}
