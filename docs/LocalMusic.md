# Device music

On Android, Home and Collections have a **Sync device music** button. This is the only
entry point that requests audio access or scans the device. Startup, catalog loading,
artwork repair and playback do not request storage permissions. Denied access offers an
explicit app-settings button; existing library records remain intact.

Android 13+ uses `READ_MEDIA_AUDIO`. Android 12 and earlier use `READ_EXTERNAL_STORAGE`
with a manifest maximum SDK of 32. No write-storage or all-files permission is requested.
The scanner reads Android's indexed shared audio through MediaStore, on a worker, including
internal and removable volumes. Files hidden from Android's media index are not discovered.
See [Android shared-media access](https://developer.android.com/training/data-storage/shared/media)
and [MAUI runtime permissions](https://learn.microsoft.com/dotnet/maui/platform-integration/appmodel/permissions).

Device songs retain their content URI and are grouped by their immediate parent folder.
Folder identity includes the storage volume and path, so two folders called Music remain
separate. A custom collection with that name also remains separate. Folder cards display
their source location and are labelled Device folder. All music includes both app downloads
and synced songs. Download history continues to describe app downloads only.

Folder groups are virtual memberships. Downloading or adding a song to one never writes to
that directory. App downloads retain their private app-data paths. Sync replaces automatic
folder membership while preserving explicit memberships, including downloads added to folder
groups and local songs manually added to other groups. Missing indexed audio is removed from
the catalog on a successful sync; a folder group containing manually added songs remains.

SQLite schema 2 adds source ownership, folder metadata and automatic-membership markers.
Migration preserves version-one downloads, artwork, identities and memberships. Each sync
reconciles in one transaction before publishing UI state. Denial, cancellation, provider failure
or a failed transaction cannot publish a partial scan. Cached device references survive app
restart without querying shared storage or mistaking content URIs for missing app files.

Local playback uses Android MediaPlayer with the original content URI. It does not copy the
song to a folder or buffer the entire file into the stream-based download player. Seek, pause,
queue navigation and native media controls use the same player-service queue. Revoked access
or a decoding failure stops the previous player and shows a playback error without prompting.
Supported audio formats depend on the device's Android decoder.

Removing synced tracks or deleting their group removes library references only. Original
device files are never moved or deleted. App-owned downloads keep the existing confirmed
deletion behavior. Sync can rediscover device songs removed from the library.

The offline regression suite covers migration, explicit permission timing, denial/revocation,
cancelled and overlapping scans, rollback, duplicate names and sources, repeated sync, moved
and missing entries, manual memberships, downloads to folder groups, original-file preservation,
restart and URI playback controls. `/preview/local-music` simulates successful and denied Sync
flows using the production Razor UI. Native permission prompts, MediaStore enumeration and
actual audio decoding still require Android device verification.

Device-wide sync is currently Android only. Other platform builds retain their existing
downloaded library and do not display the device-sync button.
