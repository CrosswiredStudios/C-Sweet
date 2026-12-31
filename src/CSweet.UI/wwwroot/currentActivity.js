import { enableTitleTooltips } from './js/titleTooltip.js';

const bindings = new WeakMap();

export function sync(root, reference, key) {
    let state = bindings.get(root);
    if (!state) {
        state = { reference, key: null, feed: null };
        state.disposeTitles = enableTitleTooltips(root, '.activity-title-text, .activity-card-scope', '.activity-title-link');
        state.keyboard = event => {
            if (!event.defaultPrevented && event.key === 'Escape' && state.key && root.contains(event.target)) {
                event.preventDefault();
                state.reference.invokeMethodAsync('CloseDetails').catch(() => {});
            }
        };
        document.addEventListener('keydown', state.keyboard);
        bindings.set(root, state);
    }
    if (key !== state.key) {
        if (key) root.querySelector('[data-activity-close]')?.focus({ preventScroll: true });
        else [...root.querySelectorAll('[data-current-activity-open]')]
            .find(button => button.dataset.currentActivityOpen === state.key)?.focus({ preventScroll: true });
        state.key = key;
    }
    const feed = root.querySelector('[data-activity-feed]');
    if (feed !== state.feed) {
        state.feed?.removeEventListener('scroll', state.scroll);
        state.observer?.disconnect();
        state.feed = feed;
        state.scroll = () => {
            if (feed.getAttribute('aria-live') === 'polite' && feed.scrollHeight - feed.scrollTop - feed.clientHeight > 40)
                state.reference.invokeMethodAsync('StopFollowing').catch(() => {});
        };
        feed?.addEventListener('scroll', state.scroll, { passive: true });
        if (feed) {
            // Model frames render inside the inspector without a parent render.
            state.observer = new MutationObserver(() => followLatest(state));
            state.observer.observe(feed, { subtree: true, childList: true, characterData: true,
                attributes: true, attributeFilter: ['aria-live'] });
        }
    }
    followLatest(state);
}

function followLatest(state) {
    const feed = state.feed;
    if (feed?.getAttribute('aria-live') === 'polite') {
        feed.scrollTop = feed.scrollHeight;
    }
}

export function dispose(root) {
    const state = bindings.get(root);
    if (!state) return;
    document.removeEventListener('keydown', state.keyboard);
    state.disposeTitles();
    state.feed?.removeEventListener('scroll', state.scroll);
    state.observer?.disconnect();
    bindings.delete(root);
}
