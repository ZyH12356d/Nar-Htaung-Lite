const views = new WeakMap();
export function connect(viewport, receiver) {
    const previous = views.get(viewport);
    disconnect(viewport);
    const controller = new AbortController();
    const view = { controller, following: true, active: previous?.active ?? -1,
        content: previous?.content ?? null, lines: previous?.lines ?? [] };
    views.set(viewport, view);
    const pause = () => {
        if (!view.following) return;
        // Handle the whole gesture locally; pointer/touch/wheel events need one callback.
        view.following = false;
        viewport.scrollTo({ top: viewport.scrollTop, behavior: 'instant' });
        receiver.invokeMethodAsync('PauseFollowing').catch(() => {});
    };
    for (const event of ['wheel', 'touchstart', 'pointerdown'])
        viewport.addEventListener(event, pause, { passive: true, signal: controller.signal });
    viewport.addEventListener('keydown', event => {
        if (['ArrowDown', 'ArrowUp', 'PageDown', 'PageUp', 'Home', 'End', ' '].includes(event.key)) pause();
    }, { signal: controller.signal });
}

export function update(viewport, index) {
    const view = views.get(viewport);
    if (!view) return;
    if (view.content !== viewport.firstElementChild) {
        view.content = viewport.firstElementChild;
        view.lines = Array.from(viewport.querySelectorAll('[data-line]'));
        view.active = -1;
    }
    index = Math.max(-1, Math.min(index, view.lines.length - 1));
    if (index !== view.active) {
        // Playback touches only the old/new active lines. Seeks update the changed
        // range, without rebuilding text or recreating every line's event handler.
        const start = Math.max(0, Math.min(view.active, index));
        const end = Math.max(view.active, index);
        for (let i = start; i <= end; i++) {
            const line = view.lines[i];
            line.classList.toggle('is-past', i < index);
            line.classList.toggle('is-current', i === index);
            if (i === index) line.setAttribute('aria-current', 'true');
            else line.removeAttribute('aria-current');
        }
        view.active = index;
    }
    if (view.following) follow(viewport, view);
}

export function resume(viewport, index) {
    const view = views.get(viewport);
    if (!view) return;
    view.following = true;
    update(viewport, index);
}

function follow(viewport, view) {
    const line = view.lines[Math.max(0, view.active)];
    if (!line) return;
    const top = line.getBoundingClientRect().top - viewport.getBoundingClientRect().top + viewport.scrollTop
        - viewport.clientHeight * 0.35 + line.clientHeight / 2;
    viewport.scrollTo({ top: Math.max(0, top), behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'auto' : 'smooth' });
}
export function disconnect(viewport) { views.get(viewport)?.controller.abort(); views.delete(viewport); }
