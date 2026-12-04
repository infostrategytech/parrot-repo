// A card swiped to decide (designer, 20 October 2026, the web's Knowledge review; on the phone 24 November 2026):
// right, yes; left, no; up, later. The card follows the finger, tilting, with its stamp showing as it goes (--swipe
// from -1 to 1, --lift from 0 to 1); past a third of its width (or a flick) it flies off and the page decides;
// short of that, it settles back. Nothing starts on a button, a link or a box, and the screen's own sideways
// swipes leave this card alone (data-tab-swipe-ignore).
export function swipe(card, dotnet, method) {
  let start = null, dx = 0, dy = 0, at = 0;
  card.setAttribute("data-tab-swipe-ignore", "");

  const settle = () => {
    card.style.transition = "transform 200ms ease-out";
    card.style.transform = "";
    card.style.removeProperty("--swipe");
    card.style.removeProperty("--lift");
    setTimeout(() => { card.style.transition = ""; }, 220);
  };

  const down = (event) => {
    if (event.pointerType === "mouse" || card.dataset.swipe !== "true") return;
    if (event.target.closest("button, a, textarea, input")) return;
    start = { x: event.clientX, y: event.clientY };
    at = performance.now();
    dx = dy = 0;
    card.setPointerCapture?.(event.pointerId);
    card.classList.add("is-dragging");
  };

  const move = (event) => {
    if (!start) return;
    dx = event.clientX - start.x;
    dy = event.clientY - start.y;
    const width = card.getBoundingClientRect().width || 1;
    const pull = Math.max(-1, Math.min(1, dx / (width * 0.35)));
    card.style.transform = `translate(${dx}px, ${Math.min(0, dy)}px) rotate(${pull * 12}deg)`;
    card.style.setProperty("--swipe", pull.toFixed(3));
    card.style.setProperty("--lift", Math.max(0, Math.min(1, -dy / 140)).toFixed(3));
  };

  const up = () => {
    if (!start) return;
    start = null;
    card.classList.remove("is-dragging");
    const rect = card.getBoundingClientRect();
    const quick = performance.now() - at < 260;
    let way = null;
    if (dx > rect.width / 3 || (quick && dx > 60)) way = "right";
    else if (dx < -rect.width / 3 || (quick && dx < -60)) way = "left";
    else if (dy < -140 || (quick && dy < -80)) way = "up";
    if (!way) { settle(); return; }
    const off = way === "up" ? `translate(${dx}px, -120%)` : `translate(${way === "right" ? 150 : -150}%, ${Math.min(0, dy)}px) rotate(${way === "right" ? 18 : -18}deg)`;
    card.style.transition = "transform 200ms ease-in, opacity 200ms ease-in";
    card.style.transform = off;
    card.style.opacity = "0";
    navigator.vibrate?.(8);
    setTimeout(() => dotnet.invokeMethodAsync(method, way).catch(() => {}), 190);
  };

  const cancel = () => { if (!start) return; start = null; card.classList.remove("is-dragging"); settle(); };

  card.addEventListener("pointerdown", down);
  card.addEventListener("pointermove", move);
  card.addEventListener("pointerup", up);
  card.addEventListener("pointercancel", cancel);

  return {
    dispose() {
      card.removeEventListener("pointerdown", down);
      card.removeEventListener("pointermove", move);
      card.removeEventListener("pointerup", up);
      card.removeEventListener("pointercancel", cancel);
    },
  };
}
