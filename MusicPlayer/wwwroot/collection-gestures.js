export function register(page) {
    if (!page?.isConnected) return null;
    const listeners = new AbortController();
    const { signal } = listeners;
    const cardSelector = '[data-collection-hold]';
    let press;
    let heldCard;

    function cancelPress() {
        clearTimeout(press?.timer);
        press = undefined;
    }

    function openOptions(card) {
        const options = card.parentElement?.querySelector('[data-collection-options]');
        if (!options) return;
        options.focus({ preventScroll: true });
        options.click();
    }

    page.addEventListener('pointerdown', event => {
        cancelPress();
        heldCard = undefined;
        const card = event.target.closest(cardSelector);
        if (!card || !event.isPrimary || event.button !== 0) return;

        press = {
            id: event.pointerId,
            x: event.clientX,
            y: event.clientY,
            timer: setTimeout(() => {
                press = undefined;
                if (!card.isConnected || !card.matches(cardSelector)) return;
                heldCard = card;
                openOptions(card);
            }, 600)
        };
    }, { signal });

    document.addEventListener('pointermove', event => {
        if (press?.id === event.pointerId && Math.hypot(event.clientX - press.x, event.clientY - press.y) > 12)
            cancelPress();
    }, { signal, passive: true });
    for (const type of ['pointerup', 'pointercancel']) {
        document.addEventListener(type, event => {
            if (press?.id === event.pointerId) cancelPress();
        }, { signal });
    }
    window.addEventListener('blur', cancelPress, { signal });

    // Prevent the release click from opening the collection after a hold.
    page.addEventListener('click', event => {
        if (event.detail === 0 || !heldCard?.contains(event.target)) return;
        event.preventDefault();
        event.stopPropagation();
        heldCard = undefined;
    }, { signal, capture: true });

    page.addEventListener('contextmenu', event => {
        const card = event.target.closest(cardSelector);
        if (!card) return;
        event.preventDefault();
        if (event.button === 2) openOptions(card);
    }, { signal });
    page.addEventListener('dragstart', event => {
        if (event.target.closest(cardSelector)) event.preventDefault();
    }, { signal });

    return {
        dispose() {
            cancelPress();
            listeners.abort();
        }
    };
}
