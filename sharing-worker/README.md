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

Pass `SharingWorkerUrl` and, optionally, `SharingAuthUrl` as MSBuild properties when
building the app. The local API defaults to port 5085 on `10.0.2.2` for Android and
`127.0.0.1` elsewhere. From the repo root, an Android emulator build with both services
running on the host can use:

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -f net10.0-android -p:SharingWorkerUrl=http://10.0.2.2:8787
```

For a physical Android device over USB, use `adb reverse tcp:5085 tcp:5085` and pass
`-p:SharingAuthUrl=http://127.0.0.1:5085`. If the Worker is also local, run
`adb reverse tcp:8787 tcp:8787` and set `SharingWorkerUrl` to `http://127.0.0.1:8787`.

## Deploy to Cloudflare

Create the D1 database with `npx wrangler d1 create nar-htaung-lite-sharing` and
put the returned UUID in `wrangler.toml`. Apply the migration to that database, then
deploy. In PowerShell, pipe the contents of your public PEM to the Worker binding.

```powershell
npx wrangler d1 migrations apply nar-htaung-lite-sharing --remote
npx wrangler deploy
$publicKeyPath = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NarHtaungLite/auth-local-public.pem'
Get-Content -Raw -LiteralPath $publicKeyPath | npx wrangler secret put AUTH_PUBLIC_KEY
```

Set `SharingWorkerUrl` to the deployed HTTPS URL in the app build. The local auth
API only has to be reachable by the device that registers or signs in.

## Verify

Run `node --test` from this directory to exercise the Worker routes and migration
using Node's SQLite runtime. For an app check, share two collections containing an
overlapping track, open the codes in Search as a guest, then delete the first
collection's code. The second code should still work and retain the common track.
