// A whole-view empty state sits in the middle of the free space below whatever is above it, not at the top
// (designer, 16 December 2026). It takes the height that is left in its scrolling area, after the header above
// and anything that follows it, and centres in that. Measured in the frame it appears, before it is painted, so
// it never lands at the top and jumps. Where the page is already taller than the window it keeps its own height.
// Empty states, and any first-run block wrapped in FillSpace (the Products start card).
// Under review, the Fit height: the empty state keeps its own height and the card round it moves down into the
// middle of the free space instead, as on Agents.
const filled = document.getElementsByClassName("ds-fill-space");
const moved = new Set();
let watching = false;
let queued = false;

export function watchEmptyStateFill() {
  if (watching || typeof document === "undefined" || !document.body) return;
  watching = true;
  // Blazor adds and swaps whole elements; a class or hidden change shows a tab that was out of view.
  new MutationObserver(() => { if (filled.length) queue(); })
    .observe(document.body, { childList: true, subtree: true, attributes: true, attributeFilter: ["class", "hidden"] });
  addEventListener("resize", queue, { passive: true });
  document.fonts?.ready.then(queue);
  // Once a page's entrance has finished moving, measure again where it came to rest.
  addEventListener("animationend", () => { if (filled.length) queue(); }, true);
  queue();
}

// Once per frame, just before it is drawn.
function queue() {
  if (queued) return;
  queued = true;
  requestAnimationFrame(() => {
    queued = false;
    const kept = new Set();
    for (const el of filled) {
      if (!el.classList.contains("empty-state--fit")) { fill(el); continue; }
      const card = fit(el);
      if (card) kept.add(card);
    }
    // A card that has rows again goes back where it was.
    for (const card of moved) if (!kept.has(card)) { card.style.translate = ""; moved.delete(card); }
  });
}

function fill(el) {
  if (!el.isConnected || el.getClientRects().length === 0) return;
  const area = scrollingArea(el);
  const root = area === document.scrollingElement || area === document.documentElement;
  const box = el.getBoundingClientRect();
  const areaBox = area.getBoundingClientRect();
  const contentTop = root ? areaBox.top : areaBox.top + area.clientTop - area.scrollTop;
  const above = box.top - moving(el, area) - contentTop;
  const height = Math.floor(area.clientHeight - above - below(el, area));
  const value = height > 0 ? `${height}px` : "";
  if (el.style.getPropertyValue("--es-fill") !== value) el.style.setProperty("--es-fill", value);
  // Shown only once it has its height, so a page loaded fresh never draws it at the top first.
  if (!el.hasAttribute("data-es-measured")) el.setAttribute("data-es-measured", "");
}

// Fit: moved down by half the free space left under it, so the card sits in the middle. Only a card that holds
// nothing but the empty state moves; one with its own heading (Wallet's Transactions) just keeps its height.
// Moved with translate, which leaves the layout alone, so the measuring never feeds back on itself.
function fit(el) {
  if (!el.isConnected || el.getClientRects().length === 0) return null;
  const area = scrollingArea(el);
  // A page can carry something along under it without changing where it sits (the phone's Agents: Business
  // knowledge), marked data-es-group: the group moves, measured by the empty state alone.
  const group = el.closest("[data-es-group]");
  const card = group && area.contains(group) ? group : cardOf(el, area);
  card.style.translate = "";
  let shift = 0;
  if (card === el || card === group || holdsOnly(card, el)) {
    const root = area === document.scrollingElement || area === document.documentElement;
    const areaBox = area.getBoundingClientRect();
    const contentTop = root ? areaBox.top : areaBox.top + area.clientTop - area.scrollTop;
    const box = card.getBoundingClientRect();
    const free = area.clientHeight - (box.top - moving(card, area) - contentTop) - below(card, area);
    shift = Math.max(0, Math.floor((free - box.height) / 2));
  }
  if (shift) { card.style.translate = `0 ${shift}px`; moved.add(card); }
  if (!el.hasAttribute("data-es-measured")) el.setAttribute("data-es-measured", "");
  return shift ? card : null;
}

// How far a page's entrance motion has it from where it will rest, for now: the vertical move of every
// container round it, so the measurement is where it lands, not where it is mid-way.
function moving(el, area) {
  let y = 0;
  for (let node = el.parentElement; node && node !== area && node !== document.body; node = node.parentElement) {
    const style = getComputedStyle(node);
    if (style.transform && style.transform !== "none") y += new DOMMatrixReadOnly(style.transform).m42;
    if (style.translate && style.translate !== "none") y += parseFloat(style.translate.split(" ")[1] || "0");
  }
  return y;
}

// The card round it: the nearest ancestor with a surface of its own, or the empty state itself.
function cardOf(el, area) {
  for (let node = el.parentElement; node && node !== area && node !== document.body; node = node.parentElement) {
    const fill = getComputedStyle(node).backgroundColor;
    if (fill && fill !== "transparent" && fill !== "rgba(0, 0, 0, 0)") return node;
  }
  return el;
}

// Nothing else shows in the card: no heading, tabs or rows beside the empty state at any level inside it.
function holdsOnly(card, el) {
  for (let node = el; node !== card; node = node.parentElement) {
    for (const other of node.parentElement.children) {
      if (other === node) continue;
      const style = getComputedStyle(other);
      if (style.position === "absolute" || style.position === "fixed") continue;
      if (other.getBoundingClientRect().height > 0) return false;
    }
  }
  return true;
}

// The nearest ancestor that scrolls (the dashboard's main pane on the web), or the page itself.
function scrollingArea(el) {
  for (let node = el.parentElement; node && node !== document.body; node = node.parentElement) {
    const y = getComputedStyle(node).overflowY;
    if (y === "auto" || y === "scroll") return node;
  }
  return document.scrollingElement ?? document.documentElement;
}

// How much sits under the empty state inside the scrolling area: what follows it at every level, and the
// padding that closes each container round it.
function below(el, area) {
  const own = el.getBoundingClientRect().bottom;
  let bottom = own + parseFloat(getComputedStyle(el).marginBottom || "0");
  let node = el;
  while (node !== area && node.parentElement) {
    for (let next = node.nextElementSibling; next; next = next.nextElementSibling) {
      const style = getComputedStyle(next);
      if (style.display === "none" || style.display === "contents" || style.position === "absolute" || style.position === "fixed") continue;
      bottom = Math.max(bottom, next.getBoundingClientRect().bottom + parseFloat(style.marginBottom || "0"));
    }
    const parent = node.parentElement;
    const style = getComputedStyle(parent);
    if (style.display !== "contents") bottom += parseFloat(style.paddingBottom || "0") + parseFloat(style.borderBottomWidth || "0");
    node = parent;
  }
  return Math.max(0, bottom - own);
}
