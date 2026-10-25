import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
const script = await readFile(new URL('../MusicPlayer/wwwroot/lyrics.js', import.meta.url), 'utf8');
const lyrics = await import('data:text/javascript;base64,' + Buffer.from(script).toString('base64'));
globalThis.matchMedia = () => ({ matches: false });

function fixture(count = 400) {
    let callbacks = 0, queries = 0;
    const touched = new Set(), scrolls = [], listeners = new Map();
    const lines = Array.from({ length: count }, (_, i) => {
        const classes = new Set(), attributes = new Map();
        return { classes, attributes, clientHeight: 40,
            classList: { toggle(name, enabled) { touched.add(i); enabled ? classes.add(name) : classes.delete(name); } },
            setAttribute(name, value) { attributes.set(name, value); }, removeAttribute(name) { attributes.delete(name); },
            getBoundingClientRect() { return { top: i * 50 - viewport.scrollTop }; } };
    });
    const viewport = { firstElementChild: {}, clientHeight: 500, scrollTop: 0,
        addEventListener(event, callback, options) {
            const values = listeners.get(event) ?? new Set(); values.add(callback); listeners.set(event, values);
            options.signal.addEventListener('abort', () => values.delete(callback));
        },
        querySelectorAll() { queries++; return lines; }, getBoundingClientRect() { return { top: 0 }; },
        scrollTo(options) { scrolls.push(options); },
        dispatch(type, values = {}) { for (const listener of listeners.get(type) ?? []) listener({ type, ...values }); }
    };
    const receiver = { async invokeMethodAsync(name) { assert.equal(name, 'PauseFollowing'); callbacks++; } };
    lyrics.connect(viewport, receiver);
    return { viewport, lines, touched, scrolls, receiver, callbacks: () => callbacks, queries: () => queries };
}

test('A complete wheel/touch gesture crosses the .NET bridge once, until explicitly resumed', () => {
    const view = fixture();
    view.viewport.dispatch('pointerdown'); view.viewport.dispatch('touchstart');
    for (let i = 0; i < 100; i++) view.viewport.dispatch('wheel');
    assert.equal(view.callbacks(), 1);
    const scrolls = view.scrolls.length;
    lyrics.update(view.viewport, 6);
    assert.equal(view.scrolls.length, scrolls, 'Playback fought the manual scroll');
    lyrics.resume(view.viewport, 6);
    assert.equal(view.scrolls.at(-1).behavior, 'smooth');
    view.viewport.dispatch('touchstart'); assert.equal(view.callbacks(), 2);
    lyrics.disconnect(view.viewport);
});

test('Normal playback touches two lines in a 400-line song, without rebuilding text or rescanning the DOM', () => {
    const view = fixture(); lyrics.update(view.viewport, 200); view.touched.clear();
    lyrics.update(view.viewport, 201);
    assert.deepEqual([...view.touched], [200, 201]);
    assert.equal(view.queries(), 1);
    assert.equal(view.lines[200].classes.has('is-past'), true);
    assert.equal(view.lines[201].attributes.get('aria-current'), 'true');
    lyrics.update(view.viewport, -1);
    assert.equal(view.lines.some(line => line.classes.has('is-current') || line.classes.has('is-past')), false);
    lyrics.disconnect(view.viewport);
});

test('Replacing lyrics and reconnecting resets cached lines and removes old gesture handlers', () => {
    const view = fixture(); lyrics.update(view.viewport, 3);
    view.viewport.firstElementChild = {}; lyrics.update(view.viewport, 0); assert.equal(view.queries(), 2);
    lyrics.update(view.viewport, 10);
    lyrics.connect(view.viewport, view.receiver); lyrics.update(view.viewport, 1);
    assert.equal(view.lines.filter(line => line.classes.has('is-current')).length, 1);
    view.viewport.dispatch('wheel'); assert.equal(view.callbacks(), 1);
    lyrics.disconnect(view.viewport); view.viewport.dispatch('wheel'); assert.equal(view.callbacks(), 1);
});
