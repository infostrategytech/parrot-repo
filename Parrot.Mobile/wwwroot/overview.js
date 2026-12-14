// The Overview (designer, 8 December 2026): the swipe on Focus's stack of what needs you.

const ease = 'cubic-bezier(0.23, 1, 0.32, 1)';
const reduced = () => matchMedia('(prefers-reduced-motion: reduce)').matches;

// Focus's stack (designer, 8 December 2026): calm, and truthful to the cards underneath. The card follows a drag to the
// left without tilting; to the right it resists and springs back. Let go past a short way, or flick, and it slides off
// to the left and fades (200ms, faster than the next one's 300ms rise). One card alone always springs back.
export function bindStack(area, dotnet) {
    let card = null, pointer = null, x0 = 0, y0 = 0, dx = 0, axis = null, last = { x: 0, t: 0 }, velocity = 0;

    function leave(element) {
        return new Promise(resolve => {
            if (reduced()) { element.style.transition = 'opacity 150ms ease'; element.style.opacity = '0'; setTimeout(resolve, 140); return; }
            element.style.transition = `transform 200ms ${ease}, opacity 200ms ease`;
            element.style.transform = 'translateX(-72%)';
            element.style.opacity = '0';
            setTimeout(resolve, 180);
        });
    }
    const many = element => Number(element.closest('[data-count]')?.dataset.count ?? 0) > 1;

    function down(event) {
        const front = event.target.closest('[data-deck-front]');
        if (!front || event.target.closest('button, a') || event.button !== 0) return;
        card = front; pointer = event.pointerId; x0 = event.clientX; y0 = event.clientY; dx = 0; axis = null;
        last = { x: event.clientX, t: event.timeStamp }; velocity = 0;
    }
    function move(event) {
        if (event.pointerId !== pointer || !card) return;
        const mx = event.clientX - x0, my = event.clientY - y0;
        if (axis === null) {
            if (Math.abs(mx) < 8 && Math.abs(my) < 8) return;
            axis = Math.abs(mx) > Math.abs(my) ? 'x' : 'y';
            if (axis === 'x') card.setPointerCapture(pointer);
        }
        if (axis !== 'x') return;
        // Left follows the finger (a single card resists too); right resists, as at the end of a list.
        dx = mx < 0 && many(card) ? mx : mx * 0.15;
        const dt = Math.max(1, event.timeStamp - last.t);
        velocity = (event.clientX - last.x) / dt;
        last = { x: event.clientX, t: event.timeStamp };
        card.style.transition = 'none';
        card.style.transform = `translateX(${dx}px)`;
    }
    async function up(event) {
        if (event.pointerId !== pointer || !card) return;
        const element = card;
        card = null; pointer = null;
        if (axis !== 'x') return;
        if (many(element) && (dx < -80 || (velocity < -0.11 && dx < -24))) {
            await leave(element);
            dotnet.invokeMethodAsync('NextFromSwipe');
        } else {
            element.style.transition = `transform 320ms cubic-bezier(0.32, 0.72, 0, 1)`;
            element.style.transform = '';
        }
    }

    area.addEventListener('pointerdown', down);
    area.addEventListener('pointermove', move);
    area.addEventListener('pointerup', up);
    area.addEventListener('pointercancel', up);
    return {
        next() {
            const front = area.querySelector('[data-deck-front]');
            return front ? leave(front) : Promise.resolve();
        },
        dispose() {
            area.removeEventListener('pointerdown', down);
            area.removeEventListener('pointermove', move);
            area.removeEventListener('pointerup', up);
            area.removeEventListener('pointercancel', up);
        },
    };
}
