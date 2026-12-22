const observers = new WeakMap();
const previousFocus = new WeakMap();

function animatePanel(element, closing) {
    if (!element?.isConnected || !element.parentElement.matches('.documents-page') ||
        !element.animate || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

    // Return the space to the library as the pane slides out. The mobile overlay is out of flow.
    const overlay = getComputedStyle(element).position === 'fixed';
    const hidden = overlay
        ? { opacity: 0, transform: 'translateX(24px)' }
        : { opacity: 0, marginRight: `-${element.getBoundingClientRect().width}px` };
    const visible = overlay ? { opacity: 1, transform: 'translateX(0)' } : { opacity: 1, marginRight: '0px' };
    return element.animate(closing ? [visible, hidden] : [hidden, visible], {
        duration: closing ? 160 : 220,
        easing: closing ? 'ease-in' : 'cubic-bezier(.2,.8,.2,1)'
    });
}

export function openPanel(element) {
    previousFocus.set(element, document.activeElement);
    animatePanel(element, false);
}

export async function closePanel(element) {
    const animation = animatePanel(element, true);
    if (animation) await animation.finished.catch(() => {}); // Navigation can cancel the animation.
}

export function restoreFocus(element) {
    const previous = previousFocus.get(element);
    if (previous?.isConnected) previous.focus();
    previousFocus.delete(element);
}

export function observeWidth(element, storageKey) {
    const pixels = /^\d+(?:\.\d+)?px$/;
    try {
        const saved = localStorage.getItem(storageKey);
        if (pixels.test(saved) && parseFloat(saved) > 0) element.style.width = saved;
    } catch { /* Storage is optional. */ }

    // Native CSS resize writes an inline width. Layout constraints, scrollbars and
    // full-screen overlays change the rendered size without changing that preference.
    const observer = new MutationObserver(() => {
        const width = element.style.width;
        if (!pixels.test(width) || parseFloat(width) <= 0 || getComputedStyle(element).resize === 'none') return;
        try { localStorage.setItem(storageKey, width); } catch { /* Storage is optional. */ }
    });
    observer.observe(element, { attributes: true, attributeFilter: ['style'] });
    observers.set(element, observer);
}

export function stopObservingWidth(element) {
    const observer = observers.get(element);
    if (observer) observer.disconnect();
    observers.delete(element);
}
