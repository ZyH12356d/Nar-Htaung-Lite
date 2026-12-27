import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { runInNewContext } from 'node:vm';

const script = await readFile(new URL('../MusicPlayer/wwwroot/ui-motion.js', import.meta.url), 'utf8');

function fixture(reduced = false) {
    const document = { hidden: false, addEventListener() {}, querySelectorAll: () => [], querySelector: () => null };
    const window = {};
    runInNewContext(script, { document, window, matchMedia: () => ({ matches: reduced }), Event, setTimeout, clearTimeout });
    return { ui: window.nhlUI, document };
}

test('reduced motion and a disconnected surface close immediately', async () => {
    const element = { isConnected: true, dataset: {} };
    await fixture(true).ui.leave(element);
    element.isConnected = false;
    await fixture().ui.leave(element);
    assert.equal(element.dataset.leaving, undefined);
});

test('canceling an exit or interrupting its animation releases the caller', async () => {
    const { ui } = fixture();
    const element = {
        isConnected: true, dataset: {},
        getAnimations: () => [{ animationName: 'surface-out', finished: Promise.reject(new Error('canceled')) }]
    };
    await ui.leave(element);
    assert.equal(element.dataset.leaving, '');
    element.getAnimations = () => [{ animationName: 'surface-out', finished: new Promise(() => {}) }];
    await ui.leave(element);
});

test('Back dismisses the focused dialog before the underlying player', () => {
    const { ui, document } = fixture();
    const calls = [];
    const dialog = { dispatchEvent: event => calls.push(event.type) };
    document.activeElement = { closest: () => dialog };
    document.querySelector = () => ({ click: () => calls.push('player') });
    assert.equal(ui.dismissTopLayer(), true);
    assert.deepEqual(calls, ['cancel']);
    document.activeElement = null;
    assert.equal(ui.dismissTopLayer(), true);
    assert.deepEqual(calls, ['cancel', 'player']);
    document.querySelector = () => null;
    assert.equal(ui.dismissTopLayer(), false);
});

test('leaving Collections during gesture registration attaches no listeners', async () => {
    const source = await readFile(new URL('../MusicPlayer/wwwroot/collection-gestures.js', import.meta.url), 'utf8');
    const gestures = await import('data:text/javascript;base64,' + Buffer.from(source).toString('base64'));
    assert.equal(gestures.register(null), null);
    assert.equal(gestures.register({ isConnected: false }), null);
});
