// Observe a debuggable Android WebView while the user scrolls. No playback/style/library changes.
import { mkdir, writeFile } from 'node:fs/promises';
import { dirname } from 'node:path';
const args = process.argv.slice(2);
const option = (name, fallback) => args.includes(name) ? args[args.indexOf(name) + 1] : fallback;
const seconds = Number(option('--seconds', '20'));
const port = Number(option('--port', '9223'));
const output = option('--output', 'artifacts/lyrics-performance.json');
const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const target = targets.find(t => t.type === 'page' && t.url.startsWith('https://0.0.0.1/'));
if (!target) throw new Error('No app WebView found. Open lyrics and forward the current app process socket.');
const socket = new WebSocket(target.webSocketDebuggerUrl);
await new Promise((resolve, reject) => { socket.addEventListener('open', resolve, { once: true }); socket.addEventListener('error', reject, { once: true }); });
let nextId = 0;
const pending = new Map();
socket.addEventListener('message', event => {
    const message = JSON.parse(event.data), operation = pending.get(message.id);
    if (!operation) return;
    pending.delete(message.id);
    message.error ? operation.reject(new Error(JSON.stringify(message.error))) : operation.resolve(message.result);
});
const call = (method, params = {}) => new Promise((resolve, reject) => {
    const id = ++nextId; pending.set(id, { resolve, reject }); socket.send(JSON.stringify({ id, method, params }));
});

function capture(durationMs) {
    return new Promise((resolve, reject) => {
        const viewport = document.querySelector('.lyrics-viewport');
        if (!viewport) return reject(new Error('Open full lyrics first.'));
        const initial = { userAgent: navigator.userAgent, viewport: [innerWidth, innerHeight], devicePixelRatio,
            lines: viewport.querySelectorAll('[data-line]').length, mask: getComputedStyle(viewport).maskImage,
            visibleProgressBars: [...document.querySelectorAll('.seek-input,.mini-progress')].filter(el => el.getClientRects().length).length,
            visibleDisc: !!document.querySelector('.player-disc')?.getClientRects().length };
        const start = performance.now(), frames = [], longTasks = [], events = { scroll: 0, wheel: 0, touchstart: 0, pointerdown: 0 };
        const mutations = { lyricAttributes: 0, lyricText: 0, progress: 0 };
        const progress = document.querySelector('.lyrics-fullscreen .seek-input');
        const initialPosition = progress?.value;
        let lastPosition = initialPosition, progressChanges = 0, finished = false;
        const observer = new MutationObserver(records => {
            for (const record of records) {
                if (record.target === progress) mutations.progress++;
                else if (record.target.nodeType === Node.TEXT_NODE) mutations.lyricText++;
                else if (record.target.matches?.('[data-line]')) mutations.lyricAttributes++;
            }
        });
        observer.observe(viewport, { subtree: true, attributes: true, characterData: true, childList: true });
        if (progress) observer.observe(progress, { attributes: true });
        const input = new AbortController();
        for (const event of Object.keys(events)) viewport.addEventListener(event, () => events[event]++, { passive: true, signal: input.signal });
        let tasks;
        try { tasks = new PerformanceObserver(list => longTasks.push(...list.getEntries().map(e => ({ atMs: e.startTime - start, durationMs: e.duration })))); tasks.observe({ type: 'longtask' }); } catch {}
        const finish = () => {
            if (finished) return;
            finished = true; observer.disconnect(); tasks?.disconnect(); input.abort();
            resolve({ initial, elapsedMs: performance.now() - start, frames, longTasks, events, mutations,
                initialPosition, finalPosition: progress?.value, progressChanges, finalVisibility: document.visibilityState });
        };
        const timer = setTimeout(finish, durationMs + 1500);
        function frame(timestamp) {
            if (finished) return;
            frames.push(timestamp - start);
            if (progress?.value !== lastPosition) { progressChanges++; lastPosition = progress?.value; }
            if (timestamp - start >= durationMs) { clearTimeout(timer); finish(); } else requestAnimationFrame(frame);
        }
        requestAnimationFrame(frame);
    });
}

try {
    const waitSeconds = Number(option('--wait-seconds', '0'));
    const waitUntil = Date.now() + waitSeconds * 1000;
    while (waitSeconds > 0) {
        const ready = await call('Runtime.evaluate', { expression: "!!document.querySelector('.lyrics-viewport')", returnByValue: true });
        if (ready.result.value || Date.now() >= waitUntil) break;
        await new Promise(resolve => setTimeout(resolve, 2000));
    }
    await call('Performance.enable');
    const before = await call('Performance.getMetrics');
    const response = await call('Runtime.evaluate', { expression: `(${capture.toString()})(${seconds * 1000})`,
        awaitPromise: true, returnByValue: true, timeout: (seconds + 10) * 1000 });
    if (response.exceptionDetails) throw new Error(response.exceptionDetails.exception?.description ?? response.exceptionDetails.text);
    const report = response.result.value;
    const after = await call('Performance.getMetrics');
    const metric = (data, name) => data.metrics.find(m => m.name === name)?.value ?? 0;
    const gaps = report.frames.slice(1).map((ms, i) => ms - report.frames[i]).sort((a, b) => a - b);
    report.summary = { averageFps: report.frames.length / (report.elapsedMs / 1000),
        p95FrameGapMs: gaps[Math.floor(gaps.length * .95)] ?? 0, longestFrameGapMs: gaps.at(-1) ?? 0,
        frameGapsOver50ms: gaps.filter(g => g >= 50).length, frameGapsOver100ms: gaps.filter(g => g >= 100).length,
        longTasks: report.longTasks.length, longTaskTimeMs: report.longTasks.reduce((sum, t) => sum + t.durationMs, 0),
        events: report.events, mutations: report.mutations, progressChanges: report.progressChanges,
        metricsDelta: Object.fromEntries(['LayoutCount', 'RecalcStyleCount', 'LayoutDuration', 'RecalcStyleDuration', 'ScriptDuration', 'TaskDuration']
            .map(name => [name, metric(after, name) - metric(before, name)])) };
    await mkdir(dirname(output), { recursive: true }); await writeFile(output, JSON.stringify(report, null, 2));
    console.log(JSON.stringify({ initial: report.initial, summary: report.summary, output }, null, 2));
} finally { socket.close(); }
