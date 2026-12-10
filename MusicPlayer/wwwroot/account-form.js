export function read(form) {
    return Object.fromEntries(new FormData(form));
}
