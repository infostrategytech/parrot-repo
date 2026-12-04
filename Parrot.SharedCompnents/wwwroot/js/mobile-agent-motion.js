// Agents on the phone (designer, 29 November 2026): the agent's face is the same character on every screen, so it
// travels between them. Leaving a screen, the face's place is noted (lift); the next screen's face with the same
// agent starts there and settles into its own place (land), on the iOS sheet curve, as one object moving. Pages
// swap instantly underneath, so only the face moves. Reduced motion: no flight, the page simply changes.

let flight = null;
const reduced = () => matchMedia("(prefers-reduced-motion: reduce)").matches;
const face = id => document.querySelector(`[data-agent-face="${CSS.escape(id)}"]`);

/** Notes where an agent's face is now, just before the screen changes. A face not saved yet (creating an agent)
 *  lands as the agent it becomes: `as` is that agent's id. */
export function lift(id, as) {
  const el = face(id);
  if (!el) { flight = null; return; }
  const rect = el.getBoundingClientRect();
  // A face scrolled out of view has nowhere to fly from.
  const seen = rect.bottom > 0 && rect.top < innerHeight && rect.width > 0;
  flight = seen ? { id: as ?? id, rect, at: performance.now() } : null;
}

/** On the new screen: the face with the same agent flies in from where it was. */
export function land() {
  const from = flight;
  flight = null;
  if (!from || performance.now() - from.at > 1200 || reduced()) return;
  const el = face(from.id);
  if (!el) return;
  const to = el.getBoundingClientRect();
  if (to.width === 0) return;
  const dx = from.rect.left + from.rect.width / 2 - (to.left + to.width / 2);
  const dy = from.rect.top + from.rect.height / 2 - (to.top + to.height / 2);
  const scale = from.rect.width / to.width;
  el.animate(
    [{ transform: `translate(${dx}px, ${dy}px) scale(${scale})` }, { transform: "translate(0, 0) scale(1)" }],
    { duration: 460, easing: "cubic-bezier(0.32, 0.72, 0, 1)" });
}
