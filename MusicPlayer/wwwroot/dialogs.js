export function show(dialog, receiver, closeOnBackdrop) {
    const controller = new AbortController();
    const options = { signal: controller.signal };
    const opener = document.activeElement;
    const requestClose = () => receiver.invokeMethodAsync("RequestClose");
    dialog?.addEventListener("cancel", event => {
        event.preventDefault();
        requestClose();
    }, options);
    if (dialog && closeOnBackdrop) {
        const outside = event => {
            const box = dialog.getBoundingClientRect();
            return event.target === dialog && (event.clientX < box.left || event.clientX > box.right ||
                event.clientY < box.top || event.clientY > box.bottom);
        };
        let startedOutside = false;
        dialog.addEventListener("pointerdown", event => { startedOutside = outside(event); }, options);
        dialog.addEventListener("click", event => { if (startedOutside && outside(event)) requestClose(); }, options);
    }
    if (dialog?.isConnected) {
        dialog.showModal();
        dialog.querySelector("[autofocus]")?.focus();
    }
    return {
        reset() { if (dialog) delete dialog.dataset.leaving; },
        dispose() {
            controller.abort();
            if (dialog?.open) dialog.close();
            if (opener?.isConnected && document.activeElement === document.body && !opener.closest("[inert]"))
                opener.focus({ preventScroll: true });
        }
    };
}
