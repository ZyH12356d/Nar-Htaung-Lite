let playerOpener;
document.addEventListener("click", event => {
    if (!event.target.closest(".now-playing, dialog"))
        playerOpener = event.target.closest("[data-opens-player]");
}, true);

// A surface can disappear through navigation or a native Back action while it is closing.
window.nhlUI = {
    async leave(element) {
        if (!element?.isConnected || document.hidden || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
        element.dataset.leaving = "";
        const exit = element.getAnimations().find(animation => animation.animationName === "surface-out");
        if (!exit) return;
        let timeout;
        try {
            await Promise.race([exit.finished.catch(() => {}), new Promise(resolve => { timeout = setTimeout(resolve, 300); })]);
        } finally {
            clearTimeout(timeout);
        }
    },
    restorePlayerFocus(fallback) {
        const target = playerOpener?.isConnected && !playerOpener.closest("[inert]") ? playerOpener : fallback;
        playerOpener = null;
        target?.focus({ preventScroll: true });
    },
    dismissTopLayer() {
        const dialogs = [...document.querySelectorAll("dialog[open]")];
        const dialog = document.activeElement?.closest("dialog[open]") ?? dialogs.at(-1);
        if (dialog) {
            dialog.dispatchEvent(new Event("cancel", { cancelable: true }));
            return true;
        }
        const back = document.querySelector(".lyrics-fullscreen [data-dismiss-layer], .now-playing-header:not([inert]) [data-dismiss-layer]");
        if (!back) return false;
        back.click();
        return true;
    }
};

// Keep the record spinning independently. Only the newly decoded cover fades in.
document.addEventListener("load", event => {
    const image = event.target;
    if (!(image instanceof HTMLImageElement) || !image.matches(".player-disc img, .mini-cover img") ||
        document.hidden || image.closest("[hidden], [inert]") || matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    image.animate([{ opacity: .75 }, { opacity: 1 }], { duration: 130, easing: "ease-out" });
}, true);
