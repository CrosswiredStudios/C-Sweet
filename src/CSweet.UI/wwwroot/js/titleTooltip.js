// Measure just the hovered or keyboard-focused title. Both lists replace cards on refresh.
export function enableTitleTooltips(root, titleSelector, linkSelector) {
    const tip = root.querySelector('.title-tooltip');
    const listeners = new AbortController();
    let active;
    const hide = () => {
        if (!active) return;
        active.abort();
        active = null;
        if (tip.isConnected) tip.hidePopover?.();
        tip.textContent = '';
    };
    const show = event => {
        if (event.pointerType === 'touch') return;
        const title = event.type === 'focusin'
            ? event.target.closest(linkSelector + ':focus-visible')?.querySelector(titleSelector)
            : event.target.closest(titleSelector);
        if (!title) return;
        const fullText = () => title.closest('[data-full-title]')?.dataset.fullTitle ?? title.textContent;
        const text = fullText();
        if (title.scrollWidth <= title.clientWidth && title.textContent === text) return;
        hide();
        active = new AbortController();
        const options = { capture: true, signal: active.signal };
        if (!tip.showPopover) {
            title.title = text;
            active.signal.addEventListener('abort', () => title.removeAttribute('title'));
            return;
        }

        // Use the top layer to escape the scroll container, including at its last row.
        tip.textContent = text;
        tip.showPopover();
        const box = title.getBoundingClientRect();
        const { width, height } = tip.getBoundingClientRect();
        const left = box.left + (box.width - width) / 2;
        const top = box.top >= height + 14 ? box.top - height - 6 : box.bottom + 6;
        tip.style.left = Math.max(8, Math.min(left, window.innerWidth - width - 8)) + 'px';
        tip.style.top = Math.max(8, Math.min(top, window.innerHeight - height - 8)) + 'px';

        const observer = new MutationObserver(() => {
            if (!root.contains(title) || title.closest('[inert]') || fullText() !== text) hide();
        });
        observer.observe(root, { subtree: true, childList: true, characterData: true,
            attributes: true, attributeFilter: ['inert', 'data-full-title'] });
        active.signal.addEventListener('abort', () => observer.disconnect());
        for (const type of ['pointerdown', 'resize', 'scroll']) window.addEventListener(type, hide, options);
        window.addEventListener('keydown', e => {
            if (e.key === 'Escape') { e.preventDefault(); hide(); }
        }, options);
    };
    const options = { signal: listeners.signal };
    root.addEventListener('pointerover', show, options);
    root.addEventListener('focusin', show, options);
    root.addEventListener('pointerout', hide, options);
    root.addEventListener('focusout', hide, options);
    return () => { hide(); listeners.abort(); };
}
