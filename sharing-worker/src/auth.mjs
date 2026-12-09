const rsa = { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256" };
const utf8 = new TextDecoder("utf-8", { fatal: true });
const encoder = new TextEncoder();
let cachedKey;

function decode(segment) {
    return Uint8Array.from(atob(segment.replace(/-/g, "+").replace(/_/g, "/")), char => char.charCodeAt(0));
}

function publicKey(pem) {
    if (!pem) throw new Error("Missing AUTH_PUBLIC_KEY");
    if (cachedKey?.pem !== pem) {
        const spki = pem.replace(/-----BEGIN PUBLIC KEY-----|-----END PUBLIC KEY-----|\s/g, "");
        cachedKey = { pem, key: crypto.subtle.importKey("spki", decode(spki), rsa, false, ["verify"]) };
    }
    return cachedKey.key;
}

export async function authenticate(request, pem) {
    const authorization = request.headers.get("Authorization") ?? "";
    if (authorization.length > 4096) return null;
    const match = /^Bearer ([\w-]+)\.([\w-]+)\.([\w-]+)$/i.exec(authorization);
    if (!match) return null;

    const [, header, payload, signature] = match;
    let claims, signatureBytes;
    try {
        const metadata = JSON.parse(utf8.decode(decode(header)));
        if (metadata?.alg !== "RS256" || metadata.crit !== undefined || metadata.b64 !== undefined) return null;
        claims = JSON.parse(utf8.decode(decode(payload)));
        signatureBytes = decode(signature);
    } catch {
        return null;
    }

    const now = Math.floor(Date.now() / 1000);
    const audience = Array.isArray(claims?.aud) ? claims.aud : [claims?.aud];
    if (claims?.iss !== "nar-htaung-lite-auth" || !audience.includes("nar-htaung-lite-api") ||
        !Number.isSafeInteger(claims.exp) || claims.exp <= now ||
        (claims.nbf !== undefined && (!Number.isSafeInteger(claims.nbf) || claims.nbf > now)) ||
        typeof claims.sub !== "string" || !/^[a-f0-9]{32}$/.test(claims.sub) ||
        typeof claims.name !== "string" || !claims.name.trim() || claims.name.length > 60) return null;

    const valid = await crypto.subtle.verify(rsa, await publicKey(pem), signatureBytes, encoder.encode(`${header}.${payload}`));
    return valid ? { id: claims.sub, name: claims.name } : null;
}
