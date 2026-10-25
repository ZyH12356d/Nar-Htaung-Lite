# Download regression checks

Lyrics checks cover Burmese-safe normalization, collaboration and reversed YouTube titles,
missing artist/description credits, recording/version rejection, LRC timestamps and offsets,
seeking backwards, API errors/cancellation/Retry-After, aliases, and offline match persistence.

Long-filename checks reproduce the old suffix overflowing a filesystem component, delete
existing near-limit ASCII and Burmese filenames, verify rollback/restart recovery and backup
relocation, and download long Unicode titles with unchanged title tags and unique short paths.

Batch deletion checks cover selected/all songs, duplicate and stale song identities, overlapping
collections with keep/delete-song choices, unselected audio and cover retention, rollback after
database failures, atomic membership removal, restart persistence, confirmation snapshots,
blocked writes, and deleting currently playing songs or collections without stale playback.

Audio access checks reproduce a 403 from an unused video format through the real YoutubeClient,
then verify that the production HTTP handler avoids video/WebM probes while retaining the
highest-bitrate original M4A and byte-range resume. Real audio/player denials stay failures,
identify the rejected phase without signed URLs, and are not repeatedly requested. Private
responses and cancellation remain intact.

Pause/cancel checks exercise partial-byte retention, range seeking through the real
YoutubeExplode media stream, changed-format restarts, rapid pause/resume/retry commands,
queued and active cancellation, cancellation during stream resolution and retry backoff,
collection retention, safe final saves, and startup cleanup of owned partial files.
Notification checks cover current-track metadata and progress, pending counts, pause/resume/
cancel commands, stale intents, denied permission, and clearing after the queue finishes.

On Android, allow notifications, enqueue two songs, lock the screen, and check the download
notification's title and progress. Pause, resume, and cancel from both the notification and
Downloads. Check whole-queue controls and that playback controls remain in their own notification.
Pause/resume preserves bytes in the current app session; force-stop recovery is not supported.

Run from the repository root with the .NET 10 SDK:

```powershell
dotnet run --project tests/DownloadLogic.Tests
```

These checks exercise the production retry, file handling, and download queue code with
simulated network, disk, and tagging failures. The threading check uses the real YoutubeClient
with an in-memory HTTP handler and a dedicated simulated UI thread. It checks that synchronous
network work leaves the UI responsive, status updates return to the UI thread, and repeated
clicks cannot start overlapping downloads. No phone or live YouTube requests are required.

Audio storage checks compare a synthetic AAC fixture's encoded media payload before and after
the production metadata writer, bound embedded artwork, preserve title/artist tags and audio
properties, and verify that storage savings never select a lower-bitrate M4A stream. See
[AudioQualityAndStorage.md](../../docs/AudioQualityAndStorage.md) for the quality and size limits.

Search checks cover automatic search after a short typing pause, immediate manual submission,
clearing pending or active searches, stale pagination results, and cancellation when leaving
the page. They compile the production search code with offline HTTP and iterator fixtures.

Playlist checks use the real YoutubeClient with offline HTTP responses. They cover regular,
YouTube Music, mobile, and short share links; automatic loading from the existing search box;
continuation pages and duplicate entries; select/deselect all; cancellation; invalid, private,
and empty playlists; optional collection creation/reuse; reuse of saved audio; merging
destinations for already queued tracks; and downloading new tracks in playlist order.
The preview renders 50 tracks at a time; Download all includes every loaded playlist track.
YouTube Mix imports are separately capped at 50 tracks and labelled as snapshots. Additional
checks cover missing artist/channel fields, unavailable-only continuation pages, fallback
request cancellation, and keeping metadata parsing failures separate from access errors.

On Android, paste a public playlist link into Search, deselect a track, and download the rest.
Check Downloads and the chosen collection, then import the same playlist again to verify that
saved songs are reused. Repeat with a YouTube Music link and with collection saving disabled.

Artwork checks cover missing high-resolution images, incorrect HTTP content types,
HTML error responses, oversized files, cover cache persistence, and recovery of older downloads.

Collection checks cover existing downloads, saved song selections after restarting, adding songs
to multiple collections, concurrent additions, removing membership without deleting audio,
cleanup when a song is deleted, invalid names, failed writes, and damaged saved data.
The queue check also verifies that a failed download keeps its collection selection for retry.

On Android, also check a normal download, unavailable content, two queued songs,
and an interrupted connection. A successful download should enter the library;
an unavailable video should show the original failure reason without claiming bot detection.
Create a collection, download a song into it, and reopen the app to verify its membership.
Every downloaded song should also appear in the default All downloads collection.

Playback checks use the production PlayerService with simulated native audio and preferences.
They cover switching collections while playing or paused, next/previous/track-end boundaries,
queue updates after membership edits or downloads, restoring a collection after restarting,
ignoring stale song preferences, shuffle, repeat, and empty collections. Home initializes the
player without replacing its queue; choosing a Home track or Home shuffle selects All downloads.

Notification command checks cover Previous/Next in the active collection, repeated explicit
Play/Pause requests, metadata after skips or paused collection changes, clearing an empty queue,
and resuming the saved collection/position without opening a page.

On an Android device, expand the notification and check Previous, Pause/Play, and Next with
a custom collection and with All downloads. Repeat with the app in the background and the
screen locked. A paused notification should remain available for resuming, and emptying the
active collection should remove its notification.

SQLite checks use the actual native database, not an in-memory database substitute. They cover
one-time migration with legacy recovery copies, YouTube ID preservation and filename recovery,
transaction rollback and restart, blocked writes without blocking the UI, deletion recovery,
cover-serving boundaries, and synthetic catalogs of 100, 500 and 1,000 tracks. Image bytes are
excluded from persisted records and reloaded catalog objects. The tests use a small desktop
image processor substitute; Android builds exercise the native resizing code.

Storage and manual device verification are described in [LibraryStorage.md](../../docs/LibraryStorage.md).
Release-update checks also cover retaining existing SQLite libraries and audio, restored legacy
and SQLite paths, collection membership, failed path repairs, and refusing newer schemas without
resetting saved data. See [AndroidUpdates.md](../../docs/AndroidUpdates.md) for APK update steps.
