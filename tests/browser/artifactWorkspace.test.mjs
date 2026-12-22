import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';

const source = await readFile(new URL('../../src/CSweet.UI/wwwroot/js/artifact-workspace.js', import.meta.url), 'utf8');
const workspace = await import(`data:text/javascript;base64,${Buffer.from(source).toString('base64')}`);

test('restores the preferred width and only saves inline resizes of a resizable pane', () => {
    let saved = '640px';
    globalThis.localStorage = {
        getItem: () => saved,
        setItem: (_, width) => { saved = width; }
    };
    let changed;
    globalThis.MutationObserver = class {
        constructor(callback) { changed = callback; }
        observe(_, options) { assert.deepEqual(options.attributeFilter, ['style']); }
        disconnect() { changed = null; }
    };
    const pane = { style: {}, resize: 'horizontal' };
    globalThis.getComputedStyle = element => element;
    workspace.observeWidth(pane, 'width');
    assert.equal(pane.style.width, '640px');
    pane.style.width = '710.5px';
    changed();
    assert.equal(saved, '710.5px');
    pane.resize = 'none';
    pane.style.width = '360px';
    changed();
    assert.equal(saved, '710.5px');
    workspace.stopObservingWidth(pane);
    assert.equal(changed, null);

    globalThis.localStorage = {
        getItem() { throw new Error('Storage disabled'); },
        setItem() { throw new Error('Storage disabled'); }
    };
    pane.resize = 'horizontal';
    workspace.observeWidth(pane, 'width');
    changed();
    workspace.stopObservingWidth(pane);
});

test('only Documents animates and close waits for the exit unless motion is reduced', async () => {
    let reduced = false;
    let documents = true;
    globalThis.window = { matchMedia: () => ({ matches: reduced }) };
    globalThis.document = { activeElement: null };
    globalThis.getComputedStyle = () => ({ position: 'sticky' });
    const animations = [];
    let finish;
    const pane = {
        isConnected: true,
        parentElement: { matches: selector => documents && selector === '.documents-page' },
        getBoundingClientRect: () => ({ width: 640 }),
        animate(frames) {
            animations.push(frames);
            return { finished: new Promise(resolve => { finish = resolve; }) };
        }
    };
    workspace.openPanel(pane);
    finish();
    let closed = false;
    const closing = workspace.closePanel(pane).then(() => { closed = true; });
    await Promise.resolve();
    assert.equal(closed, false);
    assert.equal(animations[0][0].marginRight, '-640px');
    assert.deepEqual(animations[1], animations[0].toReversed());
    finish();
    await closing;
    assert.equal(closed, true);
    reduced = true;
    workspace.openPanel(pane);
    await workspace.closePanel(pane);
    reduced = false;
    documents = false;
    workspace.openPanel(pane);
    await workspace.closePanel(pane);
    assert.equal(animations.length, 2);
});
