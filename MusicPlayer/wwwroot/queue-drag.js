export function register(root, bridge) {
    if (!root?.isConnected) return { capture() {}, dispose() {} };
    const listeners = new AbortController();
    const options = { signal: listeners.signal };
    const sheet = root.closest(".queue-sheet");
    let drag, target, scrollFrame = 0, before;
    const rows = () => [...root.querySelectorAll("[data-entry]")];
    const reduced = matchMedia("(prefers-reduced-motion: reduce)");
    function capture() {
        before = reduced.matches ? null : new Map(rows().map(row => [row.dataset.entry, row.offsetTop]));
    }
    const observer = new MutationObserver(() => {
        if (!before) return;
        const moved = rows().map(row => [row, (before.get(row.dataset.entry) ?? row.offsetTop) - row.offsetTop])
            .filter(([, delta]) => delta !== 0);
        if (!moved.length) return;
        before = null;
        if (reduced.matches) return;
        for (const [row, delta] of moved)
            row.animate([{ transform: `translateY(${delta}px)` }, { transform: "none" }],
                { duration: 160, easing: "ease-out" });
    });
    observer.observe(root, { childList: true, subtree: true, attributes: true, attributeFilter: ["data-entry"] });

    function markTarget() {
        const row = document.elementFromPoint(drag.x, drag.y)?.closest("[data-entry]");
        if (target) delete target.dataset.drop;
        target = row && root.contains(row) && row !== drag.row ? row : null;
        if (target) target.dataset.drop = target.offsetTop > drag.startTop ? "after" : "before";
    }
    function scrollEdge() {
        scrollFrame = 0;
        if (!drag) return;
        const rect = sheet.getBoundingClientRect();
        const step = drag.y < rect.top + 36 ? -10 : drag.y > rect.bottom - 36 ? 10 : 0;
        if (!step) return;
        const old = sheet.scrollTop;
        sheet.scrollTop += step;
        if (sheet.scrollTop !== old) { markTarget(); scrollFrame = requestAnimationFrame(scrollEdge); }
    }
    function reset() {
        cancelAnimationFrame(scrollFrame);
        scrollFrame = 0;
        if (target) delete target.dataset.drop;
        if (drag) {
            delete drag.row.dataset.dragging;
            if (root.hasPointerCapture(drag.id)) root.releasePointerCapture(drag.id);
        }
        target = drag = null;
    }
    root.addEventListener("pointerdown", e => {
        if (drag || e.button !== 0 || !e.target.closest("[data-grip]")) return;
        const row = e.target.closest("[data-entry]");
        drag = { id: e.pointerId, from: row.dataset.entry, row, startTop: row.offsetTop, x: e.clientX, y: e.clientY };
        row.dataset.dragging = "";
        root.setPointerCapture(e.pointerId);
        e.preventDefault();
    }, options);
    root.addEventListener("pointermove", e => {
        if (drag?.id !== e.pointerId) return;
        drag.x = e.clientX;
        drag.y = e.clientY;
        markTarget();
        if (!scrollFrame) scrollFrame = requestAnimationFrame(scrollEdge);
    }, options);
    root.addEventListener("pointerup", e => {
        if (drag?.id !== e.pointerId) return;
        drag.x = e.clientX;
        drag.y = e.clientY;
        markTarget();
        const from = drag.from, to = target?.dataset.entry;
        reset();
        if (to) { capture(); bridge.invokeMethodAsync("Drop", from, to); }
    }, options);
    root.addEventListener("lostpointercapture", reset, options);
    root.addEventListener("pointercancel", reset, options);
    sheet.addEventListener("keydown", e => {
        if (drag && e.key === "Escape") { e.preventDefault(); e.stopPropagation(); reset(); }
    }, options);
    return { capture, dispose() { listeners.abort(); observer.disconnect(); reset(); } };
}
