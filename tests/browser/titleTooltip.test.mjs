import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const source = await readFile(new URL('../../src/CSweet.UI/wwwroot/js/titleTooltip.js', import.meta.url));
const { enableTitleTooltips } = await import(`data:text/javascript;base64,${source.toString('base64')}`);

test('only clipped titles show full text, with cleanup on Escape, refresh and disposal', () => {
    globalThis.window = Object.assign(new EventTarget(), { innerWidth: 320, innerHeight: 400 });
    let refresh;
    globalThis.MutationObserver = class {
        constructor(callback) { refresh = callback; }
        observe() {}
        disconnect() { refresh = null; }
    };
    const tip = {
        isConnected: true, style: {}, open: false,
        showPopover() { this.open = true; },
        hidePopover() { this.open = false; },
        getBoundingClientRect: () => ({ width: 300, height: 80 })
    };
    const title = {
        textContent: 'Read <the whole> title', scrollWidth: 100, clientWidth: 100,
        closest: () => null,
        getBoundingClientRect: () => ({ left: 0, width: 100, top: 365, bottom: 385 })
    };
    const root = Object.assign(new EventTarget(), {
        querySelector: selector => selector === '.title-tooltip' ? tip : title,
        closest: selector => selector === '.link:focus-visible' ? root : title,
        contains: element => element === title
    });
    const dispose = enableTitleTooltips(root, '.title', '.link');
    const hover = () => root.dispatchEvent(new Event('pointerover'));
    hover();
    assert.equal(tip.open, false);
    title.scrollWidth = 200;
    hover();
    assert.equal(tip.open, true);
    assert.equal(tip.textContent, title.textContent);
    assert.equal(tip.style.left, '8px');
    assert.ok(parseInt(tip.style.top) + 80 < 365);
    window.dispatchEvent(Object.assign(new Event('keydown'), { key: 'Escape' }));
    assert.equal(tip.open, false);
    root.dispatchEvent(new Event('focusin'));
    assert.equal(tip.open, true);
    title.textContent = 'Replacement';
    refresh();
    assert.equal(tip.open, false);
    hover();
    window.dispatchEvent(new Event('scroll'));
    assert.equal(tip.open, false);
    hover();
    dispose();
    hover();
    assert.equal(tip.open, false);
    assert.equal(refresh, null);
});
