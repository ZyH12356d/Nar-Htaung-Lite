# Nar Htaung Lite 1.3 Beta

Release preparation: October 26, 2026. Android version code: **4**.
Changes since release baseline **1415d10**, including the device-music feature.

## New functions

- **Device music playback:** an explicit Sync device music button on Home and Collections
  requests Android audio-read access and scans indexed shared audio. Startup does not ask
  for audio permission or scan the device.
- **Folder groups:** device songs appear under their immediate folder names. Groups keep
  separate identities for different paths/storage volumes, even when names match. Downloads
  can join these groups while remaining in private app storage. All music combines both sources.
- **Playlist downloads:** paste YouTube/YouTube Music playlist links in Search, preview the
  complete available list, choose tracks, and optionally save a collection. Mix links show
  a finite snapshot of up to 50 tracks. Unavailable entries do not block the remaining tracks.
- **Synced lyrics:** full-screen lyrics, highlighted timed lines, tap-to-seek, manual following,
  lyric previews/selection and timing adjustment. Saved choices and timing work offline;
  availability depends on LRCLIB, with plain lyrics supported too.
- **Download controls:** pause, resume and cancel one track or the whole queue. Resume retains
  received bytes when the source permits it. Android download notifications expose progress
  and actions outside the app. The queue remains session-scoped.
- **Duplicate prevention:** individual downloads, playlist imports and retries reuse saved
  video IDs, including after restart or clearing download history. Extra collection choices
  reference the existing audio rather than creating another file.
- **Queue presentation:** the current transfer appears first, other requests follow original
  request order, and completed entries move to Saved. Virtual rows and coalesced progress
  reduce rendering work for long playlists.
- **Batch library management:** select multiple tracks, collections or collection memberships;
  Select all includes matching items outside the visible viewport. Confirmed changes commit
  together. Original device audio is never moved or deleted by library removal.
- **Search as you type:** a short debounce, immediate manual submit, cancellation of abandoned
  queries, and pagination that does not publish stale results.

## Storage, reliability and playback improvements

- Preserve the highest-bitrate available original M4A stream without re-encoding the audio.
  Bound embedded artwork size; retain full titles/tags with short storage filenames.
- Support safe deletion and recovery for older long filenames. Failed database writes roll
  back staged app audio and memberships.
- Preserve existing downloads and collections across app updates and restored paths. Schema 2
  adds local ownership, folder identity and automatic memberships without resetting schema-1 data.
- Reconcile successful device scans in one transaction; denial, cancellation, provider errors
  and failed writes leave the previous catalog intact. Manual memberships survive repeated sync.
- Read device content URIs through Android MediaPlayer without buffering the complete file in
  the stream-based download player. Revoked access/decoder failures show a playback error.
- Report YouTube access/rate-limit failures with their phase rather than repeatedly retrying
  permanent denials. Filter unused stream formats before audio validation.
- Contain lyric lookup/cancellation failures so playback remains usable; reduce hidden progress
  and lyric-render work. Retain record artwork animation and native playback controls.
- Keep Debug installs separate from the release app and its private downloads.

## Updating and permissions

The release application ID remains `com.companyname.musicplayer`. Install the signed APK as
an update using the same signing certificate; do not uninstall the app or clear its storage.
This release targets 64-bit Android phones on Android 7.0 or later.

Device sync reads Android's media index; files excluded from that index are not discovered.
Audio permission is requested only by Sync. Playback formats depend on the Android decoder.
Original device files remain when removed from the library and can reappear after another Sync.
App-owned downloads retain their explicit file-deletion behavior.

## Commit audit

| Commit after 1415d10 | Main changes |
| --- | --- |
| 6503567 | Search, upgrade preservation, original audio quality and smaller artwork |
| f8443a4 | Playlist/Mix import, resumable queue controls and audio-access fixes |
| e186a2a | Synced lyrics, manual matching/timing, offline cache and rendering safeguards |
| a2e5a02 | Batch deletion, short storage/deletion names and safer recovery |
| 9bbf79f | Video-ID reuse, current-first queue and virtual download rows |
| This release preparation | Device audio/folder groups, schema-2 migration, version metadata and website updates |

## Release checklist

Prepared binary: `artifacts/releases/nar-htaung-lite-1.3.apk` (25,906,919 bytes).
SHA-256: `5f136044ee96541981f78e6187d822475c4d76ccb78386ec4766c84573f469c4`.
The signed manifest identifies `com.companyname.musicplayer`, version 1.3/code 4,
minimum SDK 24 and native ABI arm64-v8a. Certificate SHA-256 remains
`58a843e7950eec2e3ed19d5633597b6af5c76e06cd89eb09433338ba6b4f82eb`, matching
the certificate documented for the previous release.

Validation completed: 99/99 app regressions, 3/3 lyrics JavaScript checks, 7/7 website
release-script tests, signed Android Release publish and Angular production build.
Browser checks covered desktop, 390 px and 320 px layouts, current screenshot assets,
gallery keyboard wrap, mobile navigation and the v1.3 download target. Native phone
testing and public APK/website publication remain release steps.

- Run the app regression suite and the lyrics JavaScript checks.
- Build the signed arm64 Release APK, verify package/version/signing certificate, and record
  its actual byte count and SHA-256 in `website/release.config.json`.
- Upload `nar-htaung-lite-1.3.apk` to tag `v1.3` in the public `nar-htaung-releases` repository
  before deploying the website that points to that asset. Verify the public download afterward.
- Run website release-script tests, the production Angular build and responsive browser checks.
- Verify the real audio permission prompt, MediaStore scanning, device decoding and an in-place
  update on an Android phone; these checks cannot be completed without a connected device.
