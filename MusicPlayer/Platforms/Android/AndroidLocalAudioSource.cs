using Android.Content;
using Android.OS;
using Android.Provider;
using MusicPlayer.Models;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

public sealed class AndroidLocalAudioSource : ILocalAudioSource
{
    public bool IsSupported => true;
    public async Task<bool> RequestAccessAsync()
    {
        var status = await Permissions.CheckStatusAsync<AudioReadPermission>();
        if (status != PermissionStatus.Granted) status = await Permissions.RequestAsync<AudioReadPermission>();
        return status == PermissionStatus.Granted;
    }

    public Task<IReadOnlyList<LocalAudioTrack>> ScanAsync(CancellationToken cancellationToken) => Task.Run<IReadOnlyList<LocalAudioTrack>>(() =>
    {
        var resolver = global::Android.App.Application.Context.ContentResolver!;
        var modern = Build.VERSION.SdkInt >= BuildVersionCodes.Q;
        var collection = modern ? MediaStore.Audio.Media.GetContentUri("external")! : MediaStore.Audio.Media.ExternalContentUri!;
        var projection = new List<string> { "_id", "title", "artist", "_display_name", "date_added", "duration" };
        projection.AddRange(modern ? new[] { "relative_path", "volume_name" } : new[] { "_data" });
        using var signal = new CancellationSignal();
        using var registration = cancellationToken.Register(signal.Cancel);
        // A failed query is not an empty library: abort before reconciling any saved references.
        using var cursor = resolver.Query(collection, projection.ToArray(), "_size > 0", null, "date_added DESC", signal)
            ?? throw new IOException("The device music index could not be opened. Try Sync again.");
        var tracks = new List<LocalAudioTrack>();
        while (cursor.MoveToNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string Read(string name) => cursor.IsNull(cursor.GetColumnIndexOrThrow(name)) ? "" : cursor.GetString(cursor.GetColumnIndexOrThrow(name)) ?? "";
            var id = cursor.GetLong(cursor.GetColumnIndexOrThrow("_id"));
            var volume = modern ? Read("volume_name") : "external";
            if (string.IsNullOrWhiteSpace(volume)) volume = "external";
            var folder = modern ? Read("relative_path").TrimEnd('/') : Path.GetDirectoryName(Read("_data")) ?? "";
            var name = folder.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "Device music";
            var uri = ContentUris.WithAppendedId(modern ? MediaStore.Audio.Media.GetContentUri(volume)! : collection, id)!.ToString()!;
            var title = Read("title");
            if (string.IsNullOrWhiteSpace(title) || title == "<unknown>") title = Path.GetFileNameWithoutExtension(Read("_display_name"));
            if (string.IsNullOrWhiteSpace(title)) title = "Untitled audio";
            var artist = Read("artist");
            if (string.IsNullOrWhiteSpace(artist) || artist == "<unknown>") artist = "Unknown artist";
            var added = cursor.GetLong(cursor.GetColumnIndexOrThrow("date_added"));
            var date = added > 0 && added < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(added).UtcTicks : DateTime.UtcNow.Ticks;
            var location = modern ? (volume is "external_primary" or "external" ? "Internal storage/" : "External storage/") + folder : folder;
            tracks.Add(new(uri, volume + ":" + folder, name, location, title, artist, date, Math.Max(0, cursor.GetLong(cursor.GetColumnIndexOrThrow("duration")))));
        }
        return tracks;
    }, cancellationToken);

    // Let Android read the URI directly: Plugin.Maui.Audio's stream overload loads the
    // whole file into memory, which is unsuitable for large local albums/podcasts.
    public ITrackAudioPlayer CreatePlayer(string source) => new AndroidDeviceAudioPlayer(source);
    public void OpenSettings() => AppInfo.ShowSettingsUI();

    public sealed class AudioReadPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions => new[]
        {
            (Build.VERSION.SdkInt >= BuildVersionCodes.Tiramisu ? "android.permission.READ_MEDIA_AUDIO" : "android.permission.READ_EXTERNAL_STORAGE", true)
        };
    }
}
