# Android disc animation check

Measure the actual installed app's WebView while audio and progress updates are running.
The UI preview uses fixture playback and cannot verify native Android rendering smoothness.

Use a debuggable installation with USB debugging authorized. Open full Now Playing, start
a song, and keep that screen visible throughout the capture. Requires Node.js 22 or newer
and Android SDK platform-tools. From the repository root in PowerShell:

```powershell
$adb = 'C:/Program Files (x86)/Android/android-sdk/platform-tools/adb.exe'
$musicPid = (& $adb shell pidof com.companyname.musicplayer.debug).Trim()
& $adb forward tcp:9223 "localabstract:webview_devtools_remote_$musicPid"
node tools/PlaybackDiagnostics/measure-disc.mjs --seconds 20 --assert-smooth --output artifacts/disc-frame-audit.json
& $adb forward --remove tcp:9223
```

The capture only observes the app. It records requestAnimationFrame timestamps, rendered
rotation angles, animation time/state, artwork DOM mutations, progress values, visibility,
and JavaScript long tasks. Full samples are saved locally in the ignored artifacts directory.
It never changes playback, styling, or the library. Reconnect the forwarded socket after an
app restart because the process ID changes.

`--assert-smooth` returns exit code 2 for frame gaps of 100 ms or more after the first second,
rotation stalls, animation resets, a hidden WebView, or an insufficient sample count. Also
check that progressUpdates is increasing; a paused or static preview is not a valid playback
test. Average FPS depends on the device refresh rate and is not a sufficient pass criterion.
Frame callbacks do not prove every frame reached the display; use Android rendering traces
and the physical screen to corroborate a result.

For lifecycle checks, pause and confirm the angle stays fixed, resume and confirm it continues
from that angle, change tracks, and collapse/reopen the player. Repeat the capture after
redeploying the final build. An in-place Debug update must use the installed app's signing
key. Never uninstall or clear the library to work around a certificate mismatch.

## Lyrics scrolling

With the same WebView socket forwarded, open full lyrics and play a song, then run:

```powershell
node tools/PlaybackDiagnostics/measure-lyrics.mjs --seconds 20 --output artifacts/lyrics-frame-audit.json
```

Scroll manually during the capture and check Follow song afterward. The report includes
frame gaps, long tasks, gesture events, lyric/progress DOM mutations, and visible player
elements. `--wait-seconds 30` allows time to open full lyrics before recording. A preview
or a capture without changing playback position cannot establish native playback performance.
