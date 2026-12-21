export function scrollToColumn(container, columnId) {
    const column = Array.from(container?.children ?? []).find(element => element.dataset.column === columnId);
    if (!column) return;
    container.scrollTo({
        left: container.scrollLeft + column.getBoundingClientRect().left - container.getBoundingClientRect().left,
        behavior: window.matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth'
    });
}

// Measure only the ticket being read. The board can replace its cards during a refresh.
export function enableTicketTitles(board) {
    const tip = board.querySelector('.ticket-title-tooltip');
    let active;
    const hide = () => {
        if (!active) return;
        active.abort();
        active = null;
        if (tip.isConnected) tip.hidePopover();
    };
    const show = event => {
        if (event.pointerType === 'touch') return;
        const title = event.type === 'focusin'
            ? event.target.closest('.ticket-open:focus-visible')?.querySelector('.ticket-title')
            : event.target.closest('.ticket-title');
        if (!title) return;
        const text = title.closest('.ticket-open').dataset.fullTitle;
        if (title.scrollWidth <= title.clientWidth && title.textContent === text) return;
        if (!tip.showPopover) {
            title.title = text;
            return;
        }

        // A top-layer popover stays visible even in the last row of a scrolling column.
        hide();
        tip.textContent = text;
        tip.showPopover();
        const box = title.getBoundingClientRect();
        const { width, height } = tip.getBoundingClientRect();
        const left = box.left + (box.width - width) / 2;
        const top = box.top >= height + 14 ? box.top - height - 6 : box.bottom + 6;
        tip.style.left = Math.max(8, Math.min(left, window.innerWidth - width - 8)) + 'px';
        tip.style.top = Math.max(8, Math.min(top, window.innerHeight - height - 8)) + 'px';

        active = new AbortController();
        const options = { capture: true, signal: active.signal };
        for (const type of ['pointerdown', 'resize', 'scroll']) window.addEventListener(type, hide, options);
        window.addEventListener('keydown', e => { if (e.key === 'Escape') hide(); }, options);
    };
    board.addEventListener('pointerover', show);
    board.addEventListener('focusin', show);
    board.addEventListener('pointerout', hide);
    board.addEventListener('focusout', hide);
}
