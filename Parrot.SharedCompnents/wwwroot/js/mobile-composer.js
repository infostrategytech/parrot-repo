// The phone's text box (MobileComposer): tells it once the words wrap past one line, so they can take the box's whole
// width. It reports only the change to "tall"; going back to one line happens when the box is emptied (no jumping).
export function watch(root, dotnet) {
  const field = root?.querySelector('textarea');
  if (!field || root.__composer) return;
  let tall = false;
  const check = () => {
    const style = getComputedStyle(field);
    const line = parseFloat(style.lineHeight) || 24;
    const padding = parseFloat(style.paddingTop) + parseFloat(style.paddingBottom);
    const now = field.value.includes('\n') || field.scrollHeight - padding > line * 1.5;
    if (field.value.length === 0) tall = false;
    if (now && !tall) { tall = true; dotnet.invokeMethodAsync('Tall', true).catch(() => {}); }
  };
  const observer = new ResizeObserver(check);
  field.addEventListener('input', check);
  observer.observe(field);
  root.__composer = { dispose() { field.removeEventListener('input', check); observer.disconnect(); } };
}

export function unwatch(root) {
  root?.__composer?.dispose();
  if (root) delete root.__composer;
}
