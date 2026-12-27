# MusicPlayer

Press and hold a collection and choose **Share collection** to create a code.
The Shared tab manages collection codes. Recipients can paste a code into Search to
preview and download a collection as guests. Shared collections include unique downloaded
video IDs and skip synced device music or songs without an ID. For setup, see the
[sharing Worker](sharing-worker/README.md). The [UI preview](tools/UiPreview/README.md)
also runs the flow with sample accounts and codes.

The download count credits the first new song saved from a shared collection on each
app installation. Creators can allow a collection to appear in Home’s swipeable
**Top downloaded collections** row, which shows up to five ranked collections. Codes
created before this feature keep their code-only visibility until their owners opt in.

On Android, tap **Sync device music** on Home or Collections to include audio already on
the device. Permission is requested only by that action. Songs are grouped by folder name;
these groups can also contain app downloads without copying files into those folders.
**All music** combines downloads and synced songs. Original device audio is read in place
and is never deleted when removed from the library. See [Device music](docs/LocalMusic.md).

Now playing includes LRCLIB lyrics with a Spotify-style full-screen view, synchronized
line highlighting, automatic scrolling, and tap-to-seek. Choose lyrics lets you preview
and correct uncertain YouTube title matches. Confirmed matches work offline, and Timing
adjusts for video intros. See [Lyrics](docs/Lyrics.md) for matching, API, and device checks.

New downloads use short, unique storage filenames. Full song titles stay in the library and
audio tags. Deletion uses short staging names too, so older downloads with long filenames
can still be removed, rolled back after a failed save, or recovered after an interrupted delete.

Use Select tracks on Home or in All music to delete several downloaded songs at once.
Select all includes the entire current list, including tracks outside the visible scroll window.
On Home it applies to the current search filter; changing the filter clears the selection.
Confirming removes those songs from the library and all collections. App download files are
deleted; original synced device files stay in place. Cancel keeps the selection.

On the Collections screen, select several collections or use an individual collection's delete
button. The confirmation defaults to keeping downloaded songs, or you can choose to delete
their songs from the library and every collection. Only app download files are deleted;
synced originals remain on the device. Shared songs are counted and removed once.
All music is built in and cannot be deleted. Inside a custom collection, Remove selected
only removes membership and keeps downloaded audio. The add/create song picker also has Select all.
Batch changes commit together, and a failed database write restores the staged audio.

To download a YouTube playlist in Nar Htaung Lite, paste its share link into the existing
Search box. The playlist loads automatically after a short pause; the search arrow also
loads it immediately. YouTube Music playlist links and video share links containing a
`list` parameter are supported.

YouTube Mix links load a snapshot of up to 50 tracks because their recommendations keep
changing. Regular playlists load their full track list. Missing artist information is shown
as Unknown artist; explicitly unavailable entries are skipped without blocking the other tracks.

Preview the tracks, download all of them, or uncheck tracks to download a selection.
Optionally save them to a collection, using the playlist title or a name of your choice.
A collection with the same name is reused. Every download also appears in All music.
Already saved audio is reused, and tracks already in the queue are not queued twice.

Private or unavailable playlists show an error. Individual download failures can be retried
from Downloads. Clear the search box or use Cancel to stop loading a playlist.

## Home suggestions

The default build reads the public [Myanmar music](https://www.youtube.com/playlist?list=PLLKEDbHtfZQ3gnWEqFQWAiO6z-EB6u2ik),
[international music](https://www.youtube.com/playlist?list=PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI),
and [weekly test](https://www.youtube.com/playlist?list=PLLKEDbHtfZQ0ro4xiZQnQOU706nKAAIZT)
playlists directly from YouTube. The public weekly test playlist supplies the first 25
eligible songs in playlist order. To manage your own picks, set the IDs from the `list`
parameters of three public or unlisted YouTube playlist links.

```powershell
dotnet build MusicPlayer/MusicPlayer.csproj -f net10.0-android `
    -p:DiscoveryMyanmarPlaylistId=MYANMAR_PLAYLIST_ID `
    -p:DiscoveryGlobalPlaylistId=GLOBAL_PLAYLIST_ID `
    -p:DiscoveryWeeklyPlaylistId=WEEKLY_PLAYLIST_ID
```

Keep the three playlist links stable. Maintain a pool of Myanmar songs and a pool of global
songs. Home shows **For You** and **Weekly Picks** in two swipeable rows. For You offers
up to ten songs, excluding weekly picks and tracks already saved or queued when the
list is chosen. Home reuses that selection for five minutes and reshuffles on the next
visit after it expires. The app fetches the playlist pools at most once a day after a
successful load. An empty Search box shows a random selection of up to five playable
tracks from the device library.

For Weekly Picks, arrange exactly 25 distinct, available songs in the weekly playlist.
On Monday in Myanmar, publish the picks by setting the first line of the playlist
description to `Week of YYYY-MM-DD`, with that Monday's date. Edit the song order before
updating the description and keep the published edition fixed through Sunday. The app
caches an accepted edition on the device until the next Myanmar Monday, including across
app restarts. Home can show it offline. If the next edition is late or incomplete, the
last cached YouTube edition stays visible with its original date.

Audio downloads exclude unused video/WebM entries from player responses before stream validation,
so those rejected formats do not block available M4A audio. All M4A bitrates remain eligible for the
original-quality selection. If YouTube rejects the audio or player request itself, Downloads
shows that phase and HTTP 403; the app does not repeatedly send the denied request.

In Downloads, pause, resume, or cancel individual tracks, or use the whole-queue controls.
Pause keeps the received bytes; resume obtains a fresh stream URL and continues from the saved
position. Cancel discards the unfinished audio. The short final save finishes before controls
become available again. Paused tracks remain in the queue when Clear finished is used.
The queue belongs to the current app session; a force-stop/restart does not restore it, and
abandoned partial files are cleaned up when the next session starts downloading.

On Android, a separate download notification shows the current song, percentage, and remaining
track count, with Pause/Resume and Cancel actions. Allow notification permission when asked on
Android 13 or newer. The download service uses the dataSync foreground service type; it pauses
the queue if Android's background service time limit is reached. Playback uses its own notification.

## Android APK updates for v1 users

Choose an `ApplicationVersion` in `MusicPlayer/MusicPlayer.csproj` higher than every
distributed version code. The script checks against 5 and the APKs still present in
`artifacts/releases/v1-compatible`. It never edits version numbers.

Double-click `Publish-Android.cmd` on Windows. Distribute only the new APK in
`artifacts/releases/v1-compatible` after testing an in-place update on a test device.
The script signs with `%USERPROFILE%\Nar-Htaung-Lite-Signing-Vault\v1-original.keystore`
and checks the signature, v1 certificate fingerprint, package ID and both versions.
It reads the signing password from `NHL_V1_PASSWORD` or prompts with hidden input.
Keep the key private and backed up outside the repository. Users already on builds
signed with the separate NHL key need a separate update signed with that key.

For a test build without exporting a release, run
`powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Publish-Android.ps1 -CheckOnly`.
Normal .NET build outputs may remain in `bin` and `obj`.
