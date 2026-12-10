import assert from "node:assert/strict";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { DatabaseSync } from "node:sqlite";
import test from "node:test";
import worker from "../src/index.mjs";

const videoA = "aaaaaaaaaaa";
const videoB = "bbbbbbbbbbb";
const videoC = "CCCCCCCCCCC";
const videoD = "ddddddddddd";
const owner = "a".repeat(32);
const other = "b".repeat(32);

async function fixture(t) {
    const sqlite = new DatabaseSync(":memory:");
    t.after(() => sqlite.close());
    sqlite.exec(readFileSync(new URL("../migrations/0001_sharing.sql", import.meta.url), "utf8"));
    sqlite.exec(readFileSync(new URL("../migrations/0002_collection_downloads.sql", import.meta.url), "utf8"));
    const db = {
        prepare(sql) {
            return {
                bind(...params) {
                    const stmt = sqlite.prepare(sql);
                    return {
                        first: async () => stmt.get(...params) ?? null,
                        all: async () => ({ results: stmt.all(...params) }),
                        run: async () => stmt.columns().length
                            ? { results: stmt.all(...params) }
                            : { results: [], meta: stmt.run(...params) }
                    };
                }
            };
        },
        async batch(statements) {
            sqlite.exec("BEGIN");
            const results = [];
            try {
                for (const statement of statements) results.push(await statement.run());
                sqlite.exec("COMMIT");
                return results;
            } catch (error) {
                sqlite.exec("ROLLBACK");
                throw error;
            }
        }
    };
    const algorithm = { name: "RSASSA-PKCS1-v1_5", hash: "SHA-256", modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]) };
    const keys = await crypto.subtle.generateKey(algorithm, true, ["sign", "verify"]);
    const publicKey = Buffer.from(await crypto.subtle.exportKey("spki", keys.publicKey)).toString("base64");
    const env = { DB: db, AUTH_PUBLIC_KEY: `-----BEGIN PUBLIC KEY-----\n${publicKey}\n-----END PUBLIC KEY-----` };
    const encode = value => Buffer.from(JSON.stringify(value)).toString("base64url");
    async function token(id, claims = {}) {
        const input = `${encode({ alg: "RS256" })}.${encode({
            iss: "nar-htaung-lite-auth", aud: "nar-htaung-lite-api", sub: id, name: "Listener",
            exp: Math.floor(Date.now() / 1000) + 900, ...claims
        })}`;
        const signature = await crypto.subtle.sign(algorithm, keys.privateKey, Buffer.from(input));
        return `${input}.${Buffer.from(signature).toString("base64url")}`;
    }
    function call(method, code = "", auth, body) {
        return worker.fetch(new Request("https://sharing.test/api/shares" + (code ? "/" + code : ""), {
            method, headers: auth ? { Authorization: `Bearer ${auth}` } : undefined,
            body: body === undefined ? undefined : JSON.stringify(body)
        }), env);
    }
    const request = (name, videoIds) => ({
        name, videoIds, sourceCollectionId: "local-collection", requestId: randomUUID().replaceAll("-", "")
    });
    const songs = () => sqlite.prepare("SELECT video_id FROM songs ORDER BY id").all().map(row => row.video_id);
    const links = () => sqlite.prepare("SELECT collection_id, song_id FROM collection_songs ORDER BY collection_id, position")
        .all().map(row => [row.collection_id, row.song_id]);
    return { sqlite, call, request, songs, links, token };
}

test("shares use numeric song IDs, preserve order and only delete orphan songs", async t => {
    const { call, request, songs, links, token } = await fixture(t);
    const firstOwner = await token(owner);
    const secondOwner = await token(other);
    const firstRequest = request("First", [videoA, videoB, videoB, videoC]);
    const first = await call("POST", "", firstOwner, firstRequest);
    assert.equal(first.status, 201);
    const { code: firstCode } = await first.json();
    const replay = await call("POST", "", firstOwner, firstRequest);
    assert.equal(replay.status, 200);
    assert.equal((await replay.json()).code, firstCode);
    const second = await call("POST", "", secondOwner, request("Second", [videoC, videoD]));
    assert.equal(second.status, 201);
    const { code: secondCode } = await second.json();
    assert.deepEqual(songs(), [videoA, videoB, videoC, videoD]);
    assert.deepEqual(links(), [[1, 1], [1, 2], [1, 3], [2, 3], [2, 4]]);
    const guest = await call("GET", firstCode.toLowerCase());
    assert.deepEqual(await guest.json(), { code: firstCode, name: "First", ownerName: "Listener", videoIds: [videoA, videoB, videoC], downloadCount: 0 });
    assert.equal((await call("DELETE", firstCode, secondOwner)).status, 404);
    assert.equal((await call("PATCH", firstCode, secondOwner, { name: "Other", videoIds: ["eeeeeeeeeee"] })).status, 404);
    assert.deepEqual((await (await call("GET", "", secondOwner)).json()).map(share => share.code), [secondCode]);
    assert.equal((await call("DELETE", firstCode, firstOwner)).status, 204);
    assert.equal((await call("GET", firstCode)).status, 404);
    assert.deepEqual(songs(), [videoC, videoD]);
    assert.deepEqual(links(), [[2, 3], [2, 4]]);

    const updated = await call("PATCH", secondCode, secondOwner, { name: "Edited", videoIds: [videoD, videoB] });
    assert.equal(updated.status, 200);
    assert.deepEqual((await updated.json()).videoIds, [videoD, videoB]);
    assert.deepEqual(songs(), [videoD, videoB]);
    assert.equal((await call("DELETE", secondCode, secondOwner)).status, 204);
    assert.deepEqual(songs(), []);
});

test("a download receipt counts once and only opted-in shares make the top five", async t => {
    const { sqlite, call, request, token } = await fixture(t);
    const auth = await token(owner);
    const create = async (name, isListed) => (await (await call("POST", "", auth, {
        ...request(name, [videoA, videoB]), isListed
    })).json()).code;
    const download = (code, number, videoId = videoA) => call("POST", code + "/downloads", undefined, {
        receipt: number.toString(16).padStart(64, "0"), videoId
    });
    const top = async () => (await call("GET", "popular")).json();
    const hidden = await create("Code only", false);
    const shares = [];
    for (let index = 0; index < 6; index++) shares.push(await create(`Listed ${index}`, true));
    assert.deepEqual(await top(), []);
    assert.equal((await download(shares[0], 1, videoD)).status, 400);
    assert.equal((await call("POST", shares[0] + "/downloads", undefined, { receipt: "invalid", videoId: videoA })).status, 400);
    const first = await download(shares[0], 1);
    assert.equal(first.status, 200);
    assert.deepEqual(await first.json(), { downloadCount: 1 });
    assert.deepEqual(await (await download(shares[0], 1, videoB)).json(), { downloadCount: 1 });
    for (const code of shares.slice(1)) await download(code, 1);
    await download(shares[0], 2);
    for (const number of [1, 2, 3]) await download(hidden, number);
    const ranked = await top();
    assert.deepEqual(ranked.map(share => share.code), [shares[0], shares[5], shares[4], shares[3], shares[2]]);
    assert.deepEqual(ranked[0], { code: shares[0], name: "Listed 0", ownerName: "Listener", downloadCount: 2, coverVideoId: videoA });
    assert.equal((await (await call("GET", hidden)).json()).downloadCount, 3);
    assert.equal((await (await call("PATCH", shares[0], auth, { name: "Renamed" })).json()).isListed, true);
    await call("PATCH", shares[0], auth, { name: "Unlisted", isListed: false });
    assert.ok((await top()).every(share => share.code !== shares[0]));
    await call("DELETE", shares[0], auth);
    assert.equal((await download(shares[0], 3)).status, 404);
    assert.equal(sqlite.prepare("SELECT COUNT(*) AS count FROM collection_downloads").get().count, 8);
});

test("the migration keeps existing collection codes and starts them unlisted at zero", t => {
    const sqlite = new DatabaseSync(":memory:");
    t.after(() => sqlite.close());
    for (const migration of ["0001_sharing.sql", "0002_collection_downloads.sql"]) {
        sqlite.exec(readFileSync(new URL("../migrations/" + migration, import.meta.url), "utf8"));
        if (migration === "0001_sharing.sql")
            sqlite.exec("INSERT INTO collections (code, owner_id, owner_name, source_collection_id, request_id, name) VALUES ('old', 'owner', 'Owner', 'local', 'request', 'Original')");
    }
    const row = sqlite.prepare("SELECT code, name, download_count, is_listed FROM collections").get();
    assert.deepEqual({ ...row }, { code: "old", name: "Original", download_count: 0, is_listed: 0 });
});

test("expired, wrong-audience and unsigned owner requests cannot write", async t => {
    const { call, request, songs, token } = await fixture(t);
    const valid = await token(owner);
    const forged = valid.slice(0, valid.lastIndexOf(".") + 1) + Buffer.alloc(256).toString("base64url");
    const invalidTokens = [undefined, forged, await token(owner, { exp: 1 }), await token(owner, { aud: "elsewhere" })];
    for (const auth of invalidTokens)
        assert.equal((await call("POST", "", auth, request("First", [videoA]))).status, 401);
    assert.equal((await call("POST", "", valid, request("First", ["invalid"]))).status, 400);
    assert.deepEqual(songs(), []);
});
