import { authenticate } from "./auth.mjs";

const MAX_TRACKS = 500;
const MAX_BODY_BYTES = 16_384;
const codePattern = /^NHL-[A-F0-9]{20}$/;
const videoIdPattern = /^[A-Za-z0-9_-]{11}$/;
const ownerFilter = "collections.code = ? AND collections.owner_id = ?";

const selectShares = `
    SELECT collections.code, collections.name, collections.owner_name AS ownerName,
           collections.source_collection_id AS sourceCollectionId,
           (SELECT json_group_array(video_id) FROM (
               SELECT songs.video_id
               FROM collection_songs
               JOIN songs ON songs.id = collection_songs.song_id
               WHERE collection_songs.collection_id = collections.id
               ORDER BY collection_songs.position
           )) AS videoIds
    FROM collections`;

const insertSongs = `
    INSERT INTO songs (video_id)
    SELECT tracks.value FROM json_each(?) AS tracks
    WHERE EXISTS (SELECT 1 FROM collections WHERE ${ownerFilter})
    ON CONFLICT (video_id) DO NOTHING`;

const pairSongs = `
    INSERT INTO collection_songs (collection_id, song_id, position)
    SELECT collections.id, songs.id, tracks.key
    FROM json_each(?) AS tracks
    JOIN songs ON songs.video_id = tracks.value
    JOIN collections ON ${ownerFilter}
    WHERE 1
    ON CONFLICT (collection_id, song_id) DO UPDATE SET position = excluded.position`;

const headers = { "Cache-Control": "no-store" };
const json = (data, status = 200) => Response.json(data, { status, headers });
const error = (status, message) => json({ message }, status);
const unavailable = () => error(404, "This collection code isn’t available.");

function readShare(row, includeSource = false) {
    const { code, name, ownerName, sourceCollectionId, videoIds } = row;
    return { code, name, ownerName, videoIds: JSON.parse(videoIds),
        ...(includeSource ? { sourceCollectionId } : {}) };
}

async function readBody(request) {
    if (!request.body) return null;
    const reader = request.body.getReader();
    const decoder = new TextDecoder("utf-8", { fatal: true });
    let size = 0, text = "";
    try {
        for (;;) {
            const { done, value } = await reader.read();
            if (done) break;
            size += value.byteLength;
            if (size > MAX_BODY_BYTES) {
                await reader.cancel();
                return null;
            }
            text += decoder.decode(value, { stream: true });
        }
        return JSON.parse(text + decoder.decode());
    } catch {
        return null;
    } finally {
        reader.releaseLock();
    }
}

async function writeShare(request, db, owner, code) {
    const body = await readBody(request);
    const name = typeof body?.name === "string" ? body.name.trim() : "";
    if (!name || name.length > 60) return error(400, "Use a name between 1 and 60 characters.");
    const replaceTracks = !code || body.videoIds !== undefined;
    let ids;
    if (replaceTracks) {
        if (!Array.isArray(body.videoIds) || !body.videoIds.length || body.videoIds.length > MAX_TRACKS ||
            body.videoIds.some(id => typeof id !== "string" || !videoIdPattern.test(id)))
            return error(400, `Share between 1 and ${MAX_TRACKS} valid YouTube video IDs.`);
        ids = JSON.stringify([...new Set(body.videoIds)]);
    }

    if (!code) {
        if (typeof body.sourceCollectionId !== "string" || !body.sourceCollectionId.trim() || body.sourceCollectionId.length > 128 ||
            typeof body.requestId !== "string" || !/^[a-f0-9]{32}$/.test(body.requestId))
            return error(400, "A source collection and a valid request ID are required.");
        const newCode = "NHL-" + crypto.randomUUID().replaceAll("-", "").slice(-20).toUpperCase();
        const batch = await db.batch([
            db.prepare(`INSERT INTO collections (code, owner_id, owner_name, source_collection_id, request_id, name)
                VALUES (?, ?, ?, ?, ?, ?) ON CONFLICT (owner_id, request_id) DO NOTHING`)
                .bind(newCode, owner.id, owner.name, body.sourceCollectionId, body.requestId, name),
            db.prepare(insertSongs).bind(ids, newCode, owner.id),
            db.prepare(pairSongs).bind(ids, newCode, owner.id),
            db.prepare(`${selectShares} WHERE collections.owner_id = ? AND collections.request_id = ?`)
                .bind(owner.id, body.requestId)
        ]);
        return json(readShare(batch[3].results[0], true), batch[0].meta.changes ? 201 : 200);
    }

    const statements = [
        db.prepare(`UPDATE collections SET name = ?, owner_name = ? WHERE ${ownerFilter}`).bind(name, owner.name, code, owner.id)
    ];
    if (replaceTracks) {
        statements.push(
            db.prepare(insertSongs).bind(ids, code, owner.id),
            db.prepare(pairSongs).bind(ids, code, owner.id),
            db.prepare(`DELETE FROM collection_songs
                WHERE collection_id = (SELECT id FROM collections WHERE ${ownerFilter})
                  AND song_id NOT IN (
                      SELECT songs.id FROM json_each(?) AS tracks JOIN songs ON songs.video_id = tracks.value
                  )`).bind(code, owner.id, ids)
        );
    }
    statements.push(db.prepare(`${selectShares} WHERE ${ownerFilter}`).bind(code, owner.id));
    const results = await db.batch(statements);
    const updated = results.at(-1).results[0];
    return updated ? json(readShare(updated, true)) : unavailable();
}

export default {
    async fetch(request, env) {
        const path = new URL(request.url).pathname;
        const match = /^\/api\/shares(?:\/([^/]+))?$/.exec(path);
        if (!match) return unavailable();
        const code = match[1]?.toUpperCase();
        if (code && !codePattern.test(code)) return unavailable();
        const { method } = request;
        const allowed = code ? ["GET", "PATCH", "DELETE"] : ["GET", "POST"];
        if (!allowed.includes(method))
            return new Response(null, { status: 405, headers: { ...headers, Allow: allowed.join(", ") } });

        try {
            const db = env.DB;
            if (code && method === "GET") {
                const share = await db.prepare(`${selectShares} WHERE collections.code = ?`).bind(code).first();
                return share ? json(readShare(share)) : unavailable();
            }

            const owner = await authenticate(request, env.AUTH_PUBLIC_KEY);
            if (!owner) return error(401, "Sign in to manage shared collections.");
            if (method === "GET") {
                const { results } = await db.prepare(`${selectShares} WHERE collections.owner_id = ? ORDER BY collections.id DESC`)
                    .bind(owner.id).all();
                return json(results.map(row => readShare(row, true)));
            }
            if (method === "DELETE") {
                const result = await db.prepare(`DELETE FROM collections WHERE ${ownerFilter}`).bind(code, owner.id).run();
                return result.meta.changes ? new Response(null, { status: 204, headers }) : unavailable();
            }
            return await writeShare(request, db, owner, code);
        } catch (exception) {
            console.error("Sharing request failed", exception);
            return error(503, "Sharing is temporarily unavailable. Try again.");
        }
    }
};
