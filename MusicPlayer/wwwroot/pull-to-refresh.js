const attachments = new WeakMap();
const threshold = 72;
const touchSlop = 8;

export function attach(indicator, receiver) {
    const surface = indicator?.closest("[data-pull-refresh]");
    if (!surface || !surface.isConnected) return;
    detach(indicator);

    const listeners = new AbortController();
    const { signal } = listeners;
    const label = indicator.querySelector("[data-pull-label]");
    let gesture;
    let refreshing = false;

    function show(state, offset = 0) {
        const text = {
            pulling: "Pull to refresh",
            ready: "Release to refresh",
            refreshing: "Refreshing…"
        }[state] || "";
        if (label.textContent !== text) label.textContent = text;
        indicator.dataset.pullState = state;
        indicator.style.setProperty("--pull-offset", offset + "px");
    }

    function cancel() {
        gesture = undefined;
        if (!refreshing) show("idle");
    }

    function start(event) {
        cancel();
        if (refreshing || event.touches.length !== 1 || document.scrollingElement.scrollTop > 1 ||
            event.target.closest("input, textarea, select, [contenteditable]") ||
            document.querySelector("dialog[open]")) return;

        const touch = event.touches[0];
        gesture = { x: touch.clientX, y: touch.clientY, distance: 0, pulling: false };
    }

    function move(event) {
        if (!gesture) return;
        if (event.touches.length !== 1 || document.scrollingElement.scrollTop > 1) return cancel();
        const touch = event.touches[0];
        const dx = Math.abs(touch.clientX - gesture.x);
        const dy = touch.clientY - gesture.y;
        if (!gesture.pulling) {
            if (Math.max(dx, Math.abs(dy)) < touchSlop) return;
            if (dy <= 0 || dx >= dy) return cancel();
            gesture.pulling = true;
        }
        if (!event.cancelable) return cancel();
        event.preventDefault();

        gesture.distance = Math.max(dy, 0);
        const offset = Math.min(52, gesture.distance * 0.5);
        show(gesture.distance >= threshold ? "ready" : "pulling", offset);
    }

    async function end() {
        const shouldRefresh = gesture?.distance >= threshold;
        gesture = undefined;
        if (!shouldRefresh || refreshing) {
            if (!refreshing) show("idle");
            return;
        }

        refreshing = true;
        show("refreshing", 36);
        try { await receiver.invokeMethodAsync("Refresh"); }
        catch (error) { if (!signal.aborted) console.debug("Home refresh ended early.", error); }
        finally
        {
            refreshing = false;
            if (!signal.aborted) show("idle");
        }
    }

    surface.addEventListener("touchstart", start, { passive: true, signal });
    surface.addEventListener("touchmove", move, { passive: false, signal });
    surface.addEventListener("touchend", end, { passive: true, signal });
    surface.addEventListener("touchcancel", cancel, { passive: true, signal });
    attachments.set(indicator, listeners);
}

export function detach(indicator) {
    attachments.get(indicator)?.abort();
    attachments.delete(indicator);
}
