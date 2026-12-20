// Native popovers handle tap, keyboard activation, Escape and outside dismissal.
// Delegate to the strip so updated tickets keep working after portfolio refreshes.
export function bind(root) {
    if (!root) return;
    let preview, timer;
    function place(popup) {
        const anchor = popup.previousElementSibling.getBoundingClientRect();
        const box = popup.getBoundingClientRect();
        const x = anchor.left + (anchor.width - box.width) / 2;
        const y = anchor.top > box.height + 16 ? anchor.top - box.height - 6 : anchor.bottom + 6;
        popup.style.left = Math.max(12, Math.min(x, innerWidth - box.width - 12)) + "px";
        popup.style.top = Math.max(12, Math.min(y, innerHeight - box.height - 12)) + "px";
    }
    root.addEventListener("beforetoggle", event => {
        const popup = event.target;
        if (!popup.matches("[popover]")) return;
        if (event.newState === "open") {
            requestAnimationFrame(() => {
                if (popup.matches(":popover-open")) place(popup);
            });
        } else if (preview === popup) {
            preview = undefined;
        }
    }, true);
    root.addEventListener("pointerover", event => {
        if (event.pointerType !== "mouse") return;
        if (preview?.contains(event.target)) clearTimeout(timer);
        const trigger = event.target.closest(".ticket > button");
        if (!trigger) return;
        const popup = trigger.nextElementSibling;
        clearTimeout(timer);
        if (popup.matches(":popover-open")) return;
        preview = popup;
        popup.showPopover();
    });
    root.addEventListener("pointerout", event => {
        if (event.pointerType !== "mouse" || !preview || preview.parentElement.contains(event.relatedTarget)) return;
        timer = setTimeout(() => preview?.hidePopover(), 180);
    });
    root.addEventListener("click", event => {
        if (preview && event.target === preview.previousElementSibling) {
            event.preventDefault(); // Pin the hover preview until explicitly dismissed.
            preview = undefined;
        }
    });
}
