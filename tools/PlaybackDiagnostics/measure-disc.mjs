// Reads frame timings from a locally forwarded, debuggable Android WebView.
// It never changes player state or styles. Keep Now Playing visible during capture.
import { writeFile, mkdir } from 'node:fs/promises';
import { dirname } from 'node:path';

const args = process.argv.slice(2);
const option = (name, fallback) => args.includes(name) ? args[args.indexOf(name) + 1] : fallback;
const port = Number(option('--port', '9223'));
const seconds = Number(option('--seconds', '20'));
const output = option('--output', 'artifacts/disc-frame-audit.json');
const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
const target = targets.find(t => t.type === 'page' && t.url.startsWith('https://0.0.0.1/'));
if (!target) throw new Error('The app WebView was not found. Forward its debug socket first.');

const socket = new WebSocket(target.webSocketDebuggerUrl);
await new Promise((resolve, reject) => {
    socket.addEventListener('open', resolve, { once: true });
    socket.addEventListener('error', reject, { once: true });
});
let nextId = 0;
const pending = new Map();
socket.addEventListener('message', event => {
    const message = JSON.parse(event.data);
    const operation = pending.get(message.id);
    if (!operation) return;
    pending.delete(message.id);
    message.error ? operation.reject(new Error(JSON.stringify(message.error))) : operation.resolve(message.result);
});
const call = (method, params) => new Promise((resolve, reject) => {
    const id = ++nextId;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
});

function capture(durationMs) {
    return new Promise((resolve, reject) => {
        const disc = document.querySelector('.player-disc');
        if (!disc || !disc.classList.contains('is-playing')) return reject(new Error('Open Now Playing with audio playing.'));
        if (document.visibilityState !== 'visible') return reject(new Error('The WebView must be visible during capture.'));
        const cover = disc.querySelector('.cover-art');
        const rotor = getComputedStyle(cover).animationName !== 'none' ? cover : disc;
        const animation = rotor.getAnimations().find(a => a.animationName === 'record-spin');
        if (!animation) return reject(new Error('record-spin animation is missing.'));
        const initial = {
            userAgent: navigator.userAgent,
            devicePixelRatio,
            viewport: [innerWidth, innerHeight],
            animation: getComputedStyle(rotor).animation,
            rotor: rotor.className,
            layerHint: getComputedStyle(rotor).willChange,
            reducedMotion: matchMedia('(prefers-reduced-motion: reduce)').matches
        };
        const frames = [], mutations = [], longTasks = [];
        const start = performance.now();
        const observer = new MutationObserver(records => {
            for (const r of records) if (mutations.length < 200) mutations.push({
                ms: performance.now() - start, type: r.type, attribute: r.attributeName,
                target: r.target.nodeName, className: r.target.className
            });
        });
        observer.observe(disc.parentElement, { attributes: true, childList: true, subtree: true });
        let taskObserver;
        try {
            taskObserver = new PerformanceObserver(list => {
                longTasks.push(...list.getEntries().map(e => ({ ms: e.startTime - start, duration: e.duration })));
            });
            taskObserver.observe({ type: 'longtask' });
        } catch {}
        let finished = false;
        const finish = () => {
            if (finished) return;
            finished = true;
            observer.disconnect();
            taskObserver?.disconnect();
            resolve({ initial, elapsedMs: performance.now() - start, frames, mutations, longTasks,
                finalVisibility: document.visibilityState });
        };
        const timer = setTimeout(finish, durationMs + 1500);
        function sample(timestamp) {
            if (finished) return;
            const begin = performance.now();
            const matrix = new DOMMatrixReadOnly(getComputedStyle(rotor).transform);
            frames.push({ ms: timestamp - start, angle: Math.atan2(matrix.b, matrix.a) * 180 / Math.PI,
                animationTime: animation.currentTime, state: animation.playState,
                connected: rotor.isConnected, position: document.querySelector('.seek-input')?.value,
                sampleCostMs: performance.now() - begin });
            if (timestamp - start >= durationMs) { clearTimeout(timer); finish(); }
            else requestAnimationFrame(sample);
        }
        requestAnimationFrame(sample);
    });
}

try {
    const response = await call('Runtime.evaluate', {
        expression: `(${capture.toString()})(${seconds * 1000})`,
        awaitPromise: true, returnByValue: true, timeout: (seconds + 10) * 1000
    });
    if (response.exceptionDetails) throw new Error(response.exceptionDetails.exception?.description ?? response.exceptionDetails.text);
    const report = response.result.value;
    const gaps = [], stalls = [], resets = [];
    let lastMotion = report.frames[0], totalRotation = 0;
    for (let i = 1; i < report.frames.length; i++) {
        const previous = report.frames[i - 1], frame = report.frames[i];
        const delta = (frame.angle - previous.angle + 540) % 360 - 180;
        totalRotation += delta;
        if (frame.ms - previous.ms >= 100) gaps.push({ atMs: previous.ms, durationMs: frame.ms - previous.ms });
        if (frame.animationTime < previous.animationTime - 50) resets.push({ atMs: frame.ms });
        if (Math.abs(delta) > 0.005 || frame.state !== 'running') {
            if (previous.ms - lastMotion.ms >= 100) stalls.push({ atMs: lastMotion.ms, durationMs: previous.ms - lastMotion.ms });
            lastMotion = frame;
        }
    }
    const last = report.frames.at(-1);
    if (last && last.ms - lastMotion.ms >= 100) stalls.push({ atMs: lastMotion.ms, durationMs: last.ms - lastMotion.ms });
    report.summary = {
        seconds: report.elapsedMs / 1000,
        frames: report.frames.length,
        averageFps: report.frames.length / (report.elapsedMs / 1000),
        totalRotationDegrees: totalRotation,
        progressUpdates: new Set(report.frames.map(f => f.position)).size - 1,
        frameGapsOver100ms: gaps,
        rotationStallsOver100ms: stalls,
        animationResets: resets,
        artworkMutations: report.mutations.length,
        longTasks: report.longTasks
    };
    await mkdir(dirname(output), { recursive: true });
    await writeFile(output, JSON.stringify(report, null, 2));
    console.log(JSON.stringify({ initial: report.initial, summary: {
        ...report.summary,
        frameGapsOver100ms: gaps.length,
        longestFrameGapMs: Math.max(0, ...gaps.map(g => g.durationMs)),
        rotationStallsOver100ms: stalls.length,
        animationResets: resets.length,
        longTasks: report.longTasks.length
    }, output }, null, 2));
    if (args.includes('--assert-smooth') && (report.frames.length < seconds * 25 ||
        report.finalVisibility !== 'visible' || gaps.some(g => g.atMs > 1000) || stalls.length || resets.length)) {
        process.exitCode = 2;
    }
} finally {
    socket.close();
}
