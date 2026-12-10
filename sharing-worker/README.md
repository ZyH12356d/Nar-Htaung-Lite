# Collection sharing

The app registers and signs in through the [local .NET/MySQL API](../Nar-Htaung-Lite-Backend/README.md).
Configure the Worker with the API's **public PEM** in `AUTH_PUBLIC_KEY`. The private
signing key stays with the .NET API. The Worker verifies the 15-minute RS256 token
locally and uses its subject for ownership. Guests can look up a code without a token.

D1 stores `collections`, `songs` (numeric ID and unique YouTube video ID), and
`collection_songs` (numeric song ID, collection ID, and track position). The app sends
the ordered, deduplicated video IDs. One D1 batch creates a share, inserts missing
songs, and looks up all numeric IDs to pair them with the collection. An edit keeps
the code and can replace the track list in one batch. Deleting a collection
cascades to its links, and the database deletes a song when its last link is gone.
A collection can contain up to 500 distinct video IDs. The app loads track titles
from YouTube as needed and uses the existing download queue.

Migration `0002_collection_downloads.sql` adds download counts, a public listing flag
and per-collection download receipts. Existing codes start at zero and stay unlisted.
The app’s guest receipt request follows the first successful new audio save. D1 counts
a repeated receipt once, and a collection deletion removes its receipts. These are
anonymous per-installation counts.

`GET /api/shares/popular` returns up to five listed collections with positive download
counts, highest first. The app caches the ranking for five minutes. Apply the migration
before deploying the updated Worker so existing app builds can continue to use their codes.

## Run locally

Start the .NET account API using its README. In this directory, put the public PEM
on one line in a local `.dev.vars` file, with literal `\n` escapes between the PEM lines.

```dotenv
AUTH_PUBLIC_KEY="-----BEGIN PUBLIC KEY-----\nYOUR_BASE64_PUBLIC_KEY\n-----END PUBLIC KEY-----"
```

Run these commands from this directory with Node.js installed.

```powershell
npx wrangler d1 migrations apply nar-htaung-lite-sharing --local
npx wrangler dev --port 8787
```

The app defaults to the deployed Worker. To use a local Worker, pass
`SharingWorkerUrl` when building the app. Pass `SharingAuthUrl` to point login and
registration at your local API. From the repo root, an Android emulator build
with both services running on the host can use this command.

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -f net10.0-android -p:SharingWorkerUrl=http://10.0.2.2:8787 -p:SharingAuthUrl=http://10.0.2.2:5085
```

For a physical Android device over USB, use `adb reverse tcp:5085 tcp:5085` and pass
`-p:SharingAuthUrl=http://127.0.0.1:5085`. If the Worker is also local, run
`adb reverse tcp:8787 tcp:8787` and set `SharingWorkerUrl` to `http://127.0.0.1:8787`.

## Deploy to Cloudflare

The [live Worker](https://nar-htaung-lite-sharing.xotharnge.workers.dev) uses the D1
database in `wrangler.toml`. To deploy to a different Cloudflare account, create a
D1 database with `npx wrangler d1 create nar-htaung-lite-sharing` and set its UUID
in that file. Apply the migration, deploy, and configure the RSA public key.

```powershell
npx wrangler d1 migrations apply nar-htaung-lite-sharing --remote
npx wrangler deploy
$publicKeyPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NarHtaungLite/auth-local-public.pem'
Get-Content -Raw -LiteralPath $publicKeyPath | npx wrangler secret put AUTH_PUBLIC_KEY
```

Override `SharingWorkerUrl` in the app build if you deploy to a different URL.
The local auth API only has to be reachable by the device that registers or signs in.

## Verify

Run `node --test` from this directory to exercise the Worker routes and migration
using Node's SQLite runtime. For an app check, share two collections containing an
overlapping track, open the codes in Search as a guest, then delete the first
collection's code. The second code should still work and retain the common track.
