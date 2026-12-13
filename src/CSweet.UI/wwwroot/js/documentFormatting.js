// Read the live selection so formatting also works with the keyboard and pasted text.
export function format(editor, marker) {
    if (!editor?.isConnected || editor.matches(":disabled")) return;
    const { value, selectionStart: start, selectionEnd: end } = editor;
    editor.focus();
    if (marker.endsWith(" ")) {
        const from = start === 0 ? 0 : value.lastIndexOf("\n", start - 1) + 1;
        const lines = value.slice(from, end).split("\n");
        if (end > start && lines.at(-1) === "") lines.pop();
        const remove = lines.every(line => line.startsWith(marker));
        const text = lines.map(line => remove ? line.slice(marker.length) : marker + line).join("\n");
        editor.setRangeText(text, from, from + lines.join("\n").length, start === end ? "end" : "select");
    } else {
        const selected = value.slice(start, end);
        const size = marker.length;
        const remove = start >= size && value.slice(start - size, start) === marker &&
            value.slice(end, end + size) === marker;
        if (remove) {
            editor.setRangeText(selected, start - size, end + size, "select");
        } else {
            editor.setRangeText(marker + selected + marker, start, end);
            editor.setSelectionRange(start + size, end + size);
        }
    }
    editor.dispatchEvent(new Event("input", { bubbles: true }));
}
