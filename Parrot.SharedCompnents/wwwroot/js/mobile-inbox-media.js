export function blurField() {
    if (document.activeElement?.matches('input, textarea')) document.activeElement.blur();
}
export function canInsert(root, text, limit) {
    const field = root?.querySelector('textarea');
    if (!field) return false;
    return field.value.length - ((field.selectionEnd ?? 0) - (field.selectionStart ?? 0)) + text.length <= limit;
}
export function download(bytes, contentType, name) {
    const url = URL.createObjectURL(new Blob([bytes], { type: contentType }));
    const link = document.createElement('a');
    link.href = url; link.download = name; link.rel = 'noopener'; link.hidden = true;
    document.body.append(link); link.click(); link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
