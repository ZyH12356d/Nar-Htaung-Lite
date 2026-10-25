# LRCLIB lyrics

Open Now playing and scroll to the Lyrics card. Open lyrics shows a full-screen view
with bold lines, the current line highlighted, automatic scrolling, and playback controls.
Tap a timed line to seek. Scrolling by touch, wheel, or keyboard pauses following;
Follow song returns to the current line. The view stays open when skipping songs.

Choose lyrics searches LRCLIB by title or artist, including Burmese or English spellings.
Results show the artist, album, length, difference from the downloaded recording, and
whether lyrics are synced, plain, or instrumental. Preview a result before choosing
Use these lyrics. Plain lyrics remain readable without automatic scrolling or seeking.

Timing moves lyrics earlier/later in 0.5-second steps, up to five minutes either way.
A positive value delays lyrics, useful for a video's opening scene. Reset clears the delay.
This corrects a constant offset; it cannot align a different arrangement or changing tempo.

## Identification and storage

The downloaded title, author/channel, audio, and library metadata remain unchanged.
Lyrics lookup strips known promotional suffixes and tries artist/title and title/artist
interpretations. It preserves Burmese combining marks and meaningful version labels.
Collaboration separators and artist order are normalized. If needed, a short optional
YouTube metadata lookup reads structured `Track · Artist` description credits.

Automatic selection requires an exact normalized title and artist match, matching
version labels, and an audio duration within two seconds. Missing artists, different
versions, or videos with longer intros require manual selection. There is no automatic
Burmese transliteration; a confirmed selection remembers a spelling alias for the same
original title/channel so another video can use that spelling during a later search.
It still has to pass the duration check before being selected automatically.

Matches are keyed by YouTube video ID (local song ID when no video ID exists), independently
of filenames and collections. The app's private `lyrics/` directory holds a JSON record
with LRCLIB's stable record ID, lyric text, user-selection flag, and video-specific delay.
Writes replace files atomically; reads and JSON types support trimmed mobile builds.
Saved lyrics open offline. The cache is retained across song deletion/redownload, allowing
a previously confirmed match to be reused for that video. Unresolved lookups are held
in memory for ten minutes; network failures are not saved as missing lyrics.

## API contract

Reference: https://lrclib.net/docs (checked October 25, 2026).

This integration uses `GET /api/search?track_name=...&artist_name=...`, title-only
`track_name` searches, and manual `GET /api/search?q=...` requests. All return records
with `id`, `trackName`, `artistName`, `albumName`, duration in **seconds**, `instrumental`,
`plainLyrics`, and `syncedLyrics`. Additional fields are ignored for compatibility.
`syncedLyrics` is LRC with line timestamps; this implementation does not claim word timing.
The LRC parser supports fractional seconds, repeated time tags, offset tags, blank timed
instrumental gaps, and simultaneous vocals. Timing follows actual audio position every
200 ms and is recalculated after a seek, skip, or repeat.

Requests carry the app name, existing release version, and project URL in User-Agent.
The shared client serializes requests, waits 300 ms between them, honors Retry-After
on 429/503, checks status/content type before decoding, bounds responses to 2 MiB, and
supports timeouts/cancellation. Automatic resolution makes at most four searches per
attempt; it does not scan the entire library or publish lyrics. A saved match is used
before any provider or YouTube request.

Lyrics use a separate managed HTTP transport on Android. Caller cancellation and
request timeouts are normalized even when a native transport throws a nonstandard
exception. Connection failures stay in the lyrics view. An error boundary contains
unexpected lyrics errors, restores the player controls, and offers Retry lyrics.

The full lyric text renders once per selected match. The interop module updates only
the lines whose highlighting changed, and a manual gesture sends one .NET callback
until Follow song is pressed. Hidden progress bars stop rendering, the artwork is
hidden behind full lyrics, and native progress sampling keeps at most one UI callback
queued. The script is also embedded with its component assembly so Android debug
assembly updates cannot leave incompatible interop exports in the APK asset cache.

## Verification

`tests/DownloadLogic.Tests` includes regression checks for the three title formats from
the feature discussion, Myanmar marks, collaboration credits, description fallback,
recording length/version rejection, LRC parsing/seek boundaries, API errors/cancellation,
Retry-After, saved spelling aliases, and offline persistence after filename relocation.
It also reproduces native nonstandard cancellation and a blocked UI progress queue.
Run `node --test tests/lyrics-scroll.test.mjs` for manual-follow, changed-line DOM work,
and reconnect/listener checks against the actual interop module.

The UI preview uses the production lyrics services with an HTTP fixture and original
sample words. It does not contact LRCLIB/YouTube. In its lyric search, `missing` returns
no results, `plain` returns unsynced lyrics, and `busy` simulates temporary overload.
`/preview/lyrics-performance` supplies 400 original timed lines with a running fixture
clock. Search for `boundary-test` there to verify that a contained unexpected error
leaves playback controls and Retry lyrics usable.

On Android, verify a Myanmar track with available synced lyrics, pause/resume, line taps,
scrubbing, repeat, next/previous, manual selection of a romanized title, a video intro
offset, and reopening the saved match in airplane mode. A device/audio listening check
is still needed to assess the perceived sync of any specific community contribution.

### Android observation, October 25, 2026

The affected debug phone logged a native AndroidMessageHandler `Canceled` exception
escaping from LRCLIB lookup through `LyricsPanel.OnParametersSetAsync`, triggering
the global reload banner. The corrected assembly and its matching script were loaded
through the existing debug override, with the previous assembly backed up and app
data retained.

A 20-second live playback capture with 50 synced lines recorded 100 progress changes,
no lyric text mutations, no long tasks, and no frame gaps over 50 ms (largest 8.6 ms).
The matching versioned module loaded, one line was current, and the global error UI
remained hidden. This capture observed automatic following; manual scrolling and
error-boundary recovery were also exercised in the 400-line browser fixture. No
before/after device frame-rate comparison was captured.

The isolated lyrics commit snapshot passed 80/80 regression checks and its UI preview
build. The Android build and all lyrics/progress regression checks passed. The broader
working-tree suite passed 89/91 checks; unrelated artwork/long-filename download fixtures failed
temporary-file cleanup or encountered a locked staging file. The three JavaScript
gesture/highlighting tests passed.
