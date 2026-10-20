# Android updates without losing downloads

## USB debugging

Use the Debug configuration in Visual Studio. It installs **Nar Htaung Lite (Debug)** with
package ID `com.companyname.musicplayer.debug`. It has its own test library and can be
installed or removed independently of the release app.

The release app keeps its existing ID, `com.companyname.musicplayer`, and its existing
private storage. The Debug app initially has no songs; open the regular **Nar Htaung Lite**
app to use release downloads. Songs are not shared between these two Android sandboxes.

Older Debug builds used the release ID. Do not deploy those builds over a release installation.
In Visual Studio, avoid using Release with Run/Debug against the app containing your library.

## Updating a release APK

1. Keep `ApplicationId` equal to `com.companyname.musicplayer` for every release.
2. The app owner decides `ApplicationDisplayVersion` and `ApplicationVersion` before a release.
   Distributed updates should use a higher Android version code. Do not choose or bump versions
   as part of feature development, test builds, or APK packaging without the owner's instruction.
3. Sign with the **same signing key as the APK already installed**. Back up that keystore
   securely and retain it across development machines. Do not generate a replacement key
   for an update or commit keystores/passwords to Git.
4. Install the signed APK over the installed app. Android should present an update.
   Do not uninstall the app or clear its storage first.

Build a release using the existing signing configuration:

```powershell
dotnet publish MusicPlayer/MusicPlayer.csproj -f net10.0-android -c Release
```

For USB installation using Android SDK platform-tools:

```powershell
adb install -r "path/to/com.companyname.musicplayer-Signed.apk"
```

`-r` reinstalls while retaining app data. If installation reports a signing mismatch or
version downgrade, stop and correct the signing key/version. Uninstalling to bypass the
error deletes the library; application migration cannot run before that deletion.

The local 1.2 release APK inspected for this change was signed with the Android debug
certificate, SHA-256 `58a843e7950eec2e3ed19d5633597b6af5c76e06cd89eb09433338ba6b4f82eb`.
Keep that existing key to update installations made from that APK. If an APK was signed
through a different Visual Studio publishing profile, retain that profile's original key.
Choosing a different production certificate later requires a separate data-transfer plan.

## Library migration

Upgrades reuse `FileSystem.AppDataDirectory/library.db` and the audio/artwork already on disk.
App version changes do not reset the catalog or reimport stale JSON. Older `songs_cache.json`
and `collections.json` libraries migrate transactionally on first launch; the originals remain
untouched as recovery copies. Song IDs, source IDs, collection IDs, and membership are retained.

When files were restored under a different app-data path, startup resolves missing audio
paths to the matching filename in the current app-data directory and covers to existing managed
artwork files. SQLite path repairs commit together, preserve song IDs and collection links,
and run before missing-file cleanup. A failed or conflicting repair rolls back. A schema newer
than this app supports is rejected without resetting its records.

Migration requires the audio files to still exist. Android uninstall/clear-storage removes
private app files; the app cannot reconstruct those deleted downloads from metadata.

## Verify on a phone

1. Keep a release installation with downloaded songs and a custom collection. Note the count.
2. Run the new Debug configuration over USB. Confirm both apps are present, then open the
   release app and confirm its songs and collection are intact.
3. Install the new signed Release APK as an update, without uninstalling. Open it offline and
   confirm song count, covers, playback, collection membership, and saved playback position.
4. Restart the app and repeat the offline check. Download another song and check both old
   and new songs remain after a second restart.

The desktop regression suite covers library retention, legacy imports, restored paths,
transaction rollback, and refusal to reset newer schemas:

```powershell
dotnet run --project tests/DownloadLogic.Tests
```

References: [Android app signing](https://developer.android.com/studio/publish/app-signing),
[adb installation options](https://developer.android.com/tools/adb), and
[app-specific storage lifecycle](https://developer.android.com/training/data-storage/app-specific).
