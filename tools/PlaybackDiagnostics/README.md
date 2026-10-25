# Android lyrics scrolling check

Use a debuggable installation with USB debugging authorized. Open full lyrics, play
a song, and keep the screen visible. Requires Node.js 22 or newer and platform-tools.
Forward the running app's WebView socket from PowerShell:

```powershell
$adb = 'C:/Program Files (x86)/Android/android-sdk/platform-tools/adb.exe'
$musicPid = (& $adb shell pidof com.companyname.musicplayer.debug).Trim()
& $adb forward tcp:9223 "localabstract:webview_devtools_remote_$musicPid"
node tools/PlaybackDiagnostics/measure-lyrics.mjs --seconds 20 --output artifacts/lyrics-frame-audit.json
& $adb forward --remove tcp:9223
```

The script only observes the app and writes its report under the ignored artifacts
directory. Reconnect the forwarded socket after restarting the app because its process
ID changes. An in-place debug update must use the installed signing key; preserve the
library when testing updates.

Scroll manually during the capture and check Follow song afterward. The report includes
frame gaps, long tasks, gesture events, lyric/progress DOM mutations, and visible player
elements. `--wait-seconds 30` allows time to open full lyrics before recording. A preview
or a capture without changing playback position cannot establish native playback performance.
