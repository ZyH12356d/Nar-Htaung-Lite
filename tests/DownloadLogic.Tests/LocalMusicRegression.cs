using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Models;
using MusicPlayer.Services;
using Plugin.Maui.Audio;
using YoutubeExplode;
using YoutubeExplode.Common;
using YoutubeExplode.Search;

internal static class LocalMusicRegression
{
    public static async Task SyncAndMembershipAsync()
    {
        await using var test = new Fixture();
        await test.Library.LoadLibraryAsync();
        using var player = new PlayerService(new UnusedAudio(), new StubMediaNotificationService(), test.Library, test.Source);
        await player.InitializeAsync();
        Check(test.Source.PermissionRequests == 0 && test.Source.Scans == 0 && test.Source.Players == 0,
            "Startup requested device access, scanned storage, or opened device audio.");
        var download = await test.AddDownloadAsync();
        var custom = await test.Library.CreateCollectionAsync("Music", Array.Empty<string>());
        var result = await test.Sync.SyncAsync();
        Check(result.Tracks == 3 && result.Folders == 2 && test.Library.Songs.Count == 4 &&
            test.Source.PermissionOnUi && !test.Source.ScanOnUi, "Sync missed tracks or performed permissions/scanning on the wrong thread.");
        var music = test.Library.Collections.Single(c => c.FolderKey == "primary:Music");
        var sd = test.Library.Collections.Single(c => c.FolderKey == "sd:Music");
        Check(music.Name == "Music" && sd.Name == "Music" && music.Id != sd.Id && custom.Id != music.Id &&
            test.Library.GetCollectionSongs(custom.Id).Count() == 0, "Folder names merged different storage locations or a custom collection.");
        var local = test.Library.Songs.Single(s => s.FilePath == test.Source.Tracks[0].Source);
        var localId = local.Id;
        await test.Library.AddSongToCollectionsAsync(local, new[] { custom.Id, sd.Id });
        await test.Library.AddSongToCollectionsAsync(download, new[] { music.Id });

        // Exercise the actual downloader with a device-folder destination.
        var audio = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures/audio-source.m4a"));
        using var youtube = new YoutubeClient(test.Http);
        var downloader = new DownloadService(youtube, test.Library, NullLogger<DownloadService>.Instance, test.Covers,
            new StubDownloadNotificationService(), (id, token) => Task.FromResult(new DownloadSource(new MemoryStream(audio), audio.Length, id)));
        await downloader.EnqueueAsync(new VideoSearchResult("aqz-KE-bpKQ", "New app download", new Author("UC_x5XG1OV2P6uZZ5FSM9Ttw", "Artist"), null, Array.Empty<Thumbnail>()), new[] { music.Id });
        await EventuallyAsync(() => downloader.Downloads.Single().Status is DownloadStatus.Completed or DownloadStatus.Failed);
        Check(downloader.Downloads.Single().Status == DownloadStatus.Completed, "Downloading to a device folder group failed.");
        await EventuallyAsync(() => !Directory.EnumerateFiles(Path.Combine(test.AppRoot, ".downloads")).Any());
        var added = test.Library.Songs.Single(s => s.VideoId == "aqz-KE-bpKQ");
        Check(!added.IsLocal && Path.GetDirectoryName(added.FilePath) == test.AppRoot &&
            test.Library.GetCollectionSongs(music.Id).Contains(added) && Directory.EnumerateFiles(test.DeviceRoot, "*", SearchOption.AllDirectories).Count() == 3,
            "The folder destination copied app audio into shared storage or lost membership.");

        await test.Sync.SyncAsync();
        Check(test.Library.Songs.Count == 5 && test.Library.Songs.Single(s => s.FilePath == local.FilePath).Id == localId &&
            test.Library.GetCollectionSongs(music.Id).Count() == 4, "A repeated sync duplicated sources or removed manually added downloads.");
        test.Source.Tracks = new[] { test.Source.Tracks[0] with { FolderKey = "primary:Podcasts", FolderName = "Podcasts", FolderPath = "Internal/Podcasts", Title = "Updated title" }, test.Source.Tracks[2] };
        await test.Sync.SyncAsync();
        Check(test.Library.Songs.Single(s => s.Id == localId).Title == "Updated title" &&
            test.Library.GetCollectionSongs(music.Id).Count() == 2 && test.Library.GetCollectionSongs(custom.Id).Single().Id == localId &&
            test.Library.GetCollectionSongs(sd.Id).Count() == 2 && test.Library.Collections.Any(c => c.Name == "Podcasts"),
            "Reconciliation lost identities/manual membership, retained stale folder members, or removed downloads.");
        var permissions = test.Source.PermissionRequests;
        var restored = new LibraryService(test.Covers);
        await restored.LoadLibraryAsync();
        await restored.RefreshArtworkAsync();
        Check(restored.Songs.Count == 4 && restored.Songs.Count(s => s.IsLocal) == 2 && test.Source.PermissionRequests == permissions,
            "Restart discarded content URIs or requested permission automatically.");
        await test.Library.DeleteSongAsync(local);
        Check(File.Exists(test.Source.Files[local.FilePath]) && test.Library.Songs.All(s => s.Id != localId), "Removing local audio deleted the original file.");
        await test.Library.DeleteCollectionsAsync(new[] { sd.Id }, true);
        Check(test.Source.Files.Values.All(File.Exists), "Deleting a folder group deleted device audio.");
    }

    public static async Task AccessAndRollbackAsync()
    {
        await using var test = new Fixture();
        await test.Sync.SyncAsync();
        var snapshot = Snapshot(test.Library);
        var scans = test.Source.Scans;
        test.Source.Granted = false;
        await ThrowsAsync<LocalAudioAccessException>(() => test.Sync.SyncAsync());
        Check(test.Source.Scans == scans && Snapshot(test.Library) == snapshot, "Denied access scanned or erased the existing local library.");
        test.Source.Granted = true;
        test.Source.ScanOverride = _ => throw new UnauthorizedAccessException("Access revoked during query");
        await ThrowsAsync<UnauthorizedAccessException>(() => test.Sync.SyncAsync());
        Check(Snapshot(test.Library) == snapshot, "A failed provider query was treated as an empty library.");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        test.Source.ScanOverride = async token => { entered.SetResult(); await Task.Delay(Timeout.Infinite, token); return Array.Empty<LocalAudioTrack>(); };
        using var cancellation = new CancellationTokenSource();
        var pending = test.Sync.SyncAsync(cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await ThrowsAsync<InvalidOperationException>(() => test.Sync.SyncAsync());
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => pending);
        Check(Snapshot(test.Library) == snapshot, "A cancelled or overlapping scan changed the library.");

        test.Source.ScanOverride = null;
        using (var db = Open(test.AppRoot))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER RejectSync BEFORE UPDATE ON Songs WHEN NEW.IsLocal=1 BEGIN SELECT RAISE(ABORT,'Simulated failed sync'); END";
            command.ExecuteNonQuery();
        }
        await ThrowsAsync<SqliteException>(() => test.Sync.SyncAsync());
        Check(Snapshot(test.Library) == snapshot && Snapshot(await new LibraryDatabase(test.AppRoot).LoadAsync()) == snapshot,
            "A failed SQLite sync published partial changes or lost automatic memberships.");
    }

    public static async Task PlaybackAsync()
    {
        await using var test = new Fixture();
        await test.Sync.SyncAsync();
        var folder = test.Library.Collections.Single(c => c.FolderKey == "primary:Music");
        using var player = new PlayerService(new UnusedAudio(), new StubMediaNotificationService(), test.Library, test.Source);
        var local = test.Library.GetCollectionSongs(folder.Id).First();
        await player.PlayFromCollectionAsync(folder.Id, local);
        Check(player.IsPlaying && test.Source.Players == 1 && test.Source.LastSource == local.FilePath &&
            test.Source.Current?.Playing == true, "Device audio did not use the native URI player.");
        player.Seek(25);
        Check(player.CurrentPosition == 25, "Device audio seeking did not reach the active source.");
        await player.TogglePlayPause();
        Check(!player.IsPlaying, "Device audio did not pause.");
        await player.TogglePlayPause();
        await player.PlayNext();
        Check(player.IsPlaying && player.Playlist.Count == 2 && player.CurrentSong?.FilePath != local.FilePath,
            "Device folder next/previous controls escaped the active group.");
        var requests = test.Source.PermissionRequests;
        test.Source.Granted = false;
        await player.PlayPrevious();
        Check(!player.IsPlaying && player.PlaybackError.Length > 0 && test.Source.PermissionRequests == requests,
            "Revoked playback access retained old audio, hid the failure, or prompted for permission.");
    }

    public static async Task SchemaUpgradeAsync()
    {
        await using var test = new Fixture();
        var path = Path.Combine(test.AppRoot, "original.m4a");
        await File.WriteAllTextAsync(path, "keep original download");
        using (var db = Open(test.AppRoot))
        using (var command = db.CreateCommand())
        {
            command.CommandText = """
                CREATE TABLE Metadata(Key TEXT PRIMARY KEY,Value TEXT NOT NULL);
                INSERT INTO Metadata VALUES('songs_migrated','1'),('collections_migrated','1');
                CREATE TABLE Songs(Id TEXT PRIMARY KEY,Title TEXT NOT NULL,Author TEXT NOT NULL,FilePath TEXT NOT NULL UNIQUE,VideoId TEXT NOT NULL,AddedAtUtcTicks INTEGER NOT NULL,ThumbnailUrl TEXT NOT NULL,ThumbnailPath TEXT NOT NULL,ThumbnailRevision INTEGER NOT NULL);
                CREATE TABLE Collections(Id TEXT PRIMARY KEY,Name TEXT NOT NULL,NameKey TEXT NOT NULL UNIQUE,CreatedAtUtcTicks INTEGER NOT NULL);
                CREATE TABLE CollectionSongs(CollectionId TEXT NOT NULL REFERENCES Collections(Id) ON DELETE CASCADE,SongId TEXT NOT NULL REFERENCES Songs(Id) ON DELETE CASCADE,PRIMARY KEY(CollectionId,SongId));
                INSERT INTO Songs VALUES('original','Old title','Artist',$path,'jNQXAC9IVRw',123,'','',0);
                INSERT INTO Collections VALUES('favorites','Favorites','FAVORITES',123);
                INSERT INTO CollectionSongs VALUES('favorites','original');
                PRAGMA user_version=1;
                """;
            command.Parameters.AddWithValue("$path", path);
            command.ExecuteNonQuery();
        }
        var catalog = await new LibraryDatabase(test.AppRoot).LoadAsync();
        Check(catalog.Songs.Single().Id == "original" && !catalog.Songs.Single().IsLocal &&
            catalog.Songs.Single().VideoId == "jNQXAC9IVRw" && catalog.Collections.Single().SongPaths.Single() == path &&
            await File.ReadAllTextAsync(path) == "keep original download", "The v1-to-v2 upgrade damaged downloads or memberships.");
        using var upgraded = Open(test.AppRoot);
        using var check = upgraded.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        Check((long)check.ExecuteScalar()! == 2, "The local audio schema upgrade was not recorded.");
    }

    private static string Snapshot(LibraryService library) => string.Join('|', library.Songs.Select(s => s.Id + s.FilePath).Order()) + ";" + string.Join('|', library.Collections.Select(c => c.Id + ":" + string.Join(',', c.SongPaths.Order())).Order());
    private static string Snapshot(CatalogSnapshot catalog) => string.Join('|', catalog.Songs.Select(s => s.Id + s.FilePath).Order()) + ";" + string.Join('|', catalog.Collections.Select(c => c.Id + ":" + string.Join(',', c.SongPaths.Order())).Order());
    private static SqliteConnection Open(string root) { SQLitePCL.Batteries_V2.Init(); var db = new SqliteConnection($"Data Source={Path.Combine(root, "library.db")};Pooling=False;Foreign Keys=True"); db.Open(); return db; }
    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception($"Expected {typeof(T).Name}."); }
    private static async Task EventuallyAsync(Func<bool> condition) { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)); while (!await MainThread.InvokeOnMainThreadAsync(condition)) await Task.Delay(10, timeout.Token); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly DownloadCase _files = new();
        public string AppRoot { get; }
        public string DeviceRoot { get; }
        public HttpClient Http { get; } = new(new Offline());
        public CoverArtService Covers { get; }
        public LibraryService Library { get; }
        public Source Source { get; } = new();
        public LocalMusicSyncService Sync { get; }
        public Fixture()
        {
            AppRoot = Path.Combine(_files.Root, "app"); DeviceRoot = Path.Combine(_files.Root, "device");
            Directory.CreateDirectory(AppRoot); Directory.CreateDirectory(DeviceRoot); FileSystem.AppDataDirectory = AppRoot;
            for (var i = 0; i < 3; i++)
            {
                var path = Path.Combine(DeviceRoot, $"original-{i}.mp3"); File.WriteAllText(path, "untouched device audio");
                Source.Files.Add(Source.Tracks[i].Source, path);
            }
            Covers = new CoverArtService(Http, NullLogger<CoverArtService>.Instance); Library = new LibraryService(Covers); Sync = new LocalMusicSyncService(Library, Source);
        }
        public async Task<Song> AddDownloadAsync()
        {
            var song = new Song { Title = "Existing app download", FilePath = Path.Combine(AppRoot, "download.m4a"), VideoId = "jNQXAC9IVRw", ThumbnailDataUrl = ArtworkRegression.DataUrl };
            await File.WriteAllTextAsync(song.FilePath, "app audio"); await Library.AddSongAsync(song); return song;
        }
        public async ValueTask DisposeAsync() { await Library.RefreshArtworkAsync(); Http.Dispose(); _files.Dispose(); }
    }
    private sealed class Source : ILocalAudioSource
    {
        public bool IsSupported => true;
        public bool Granted = true, PermissionOnUi, ScanOnUi;
        public int PermissionRequests, Scans, Players;
        public string LastSource = "";
        public NativePlayer? Current;
        public Dictionary<string, string> Files { get; } = new();
        public IReadOnlyList<LocalAudioTrack> Tracks = new[] {
            new LocalAudioTrack("content://media/external_primary/audio/media/1", "primary:Music", "Music", "Internal/Music", "First local", "Local artist", 300),
            new LocalAudioTrack("content://media/external_primary/audio/media/2", "primary:Music", "Music", "Internal/Music", "Second local", "Local artist", 200),
            new LocalAudioTrack("content://media/sd/audio/media/3", "sd:Music", "Music", "SD card/Music", "Card local", "Card artist", 100)
        };
        public Func<CancellationToken, Task<IReadOnlyList<LocalAudioTrack>>>? ScanOverride;
        public Task<bool> RequestAccessAsync() { PermissionRequests++; PermissionOnUi = MainThread.IsMainThread; return Task.FromResult(Granted); }
        public Task<IReadOnlyList<LocalAudioTrack>> ScanAsync(CancellationToken token)
        {
            Scans++;
            if (ScanOverride is not null) return ScanOverride(token);
            return Task.Run(() => { ScanOnUi = MainThread.IsMainThread; return Tracks; }, token);
        }
        public ITrackAudioPlayer CreatePlayer(string source) { if (!Granted) throw new UnauthorizedAccessException(); Players++; LastSource = source; Check(File.ReadAllText(Files[source]) == "untouched device audio", "Device audio bytes changed."); return Current = new NativePlayer(); }
        public void OpenSettings() { }
    }
    private sealed class NativePlayer : ITrackAudioPlayer
    {
        public event EventHandler? PlaybackEnded { add { } remove { } }
        public event EventHandler? PlaybackFailed { add { } remove { } }
        public double Duration => 180;
        public double CurrentPosition { get; private set; }
        public bool Playing;
        public void Play() => Playing = true;
        public void Pause() => Playing = false;
        public void Stop() => Playing = false;
        public void Seek(double seconds) => CurrentPosition = seconds;
        public void SetVolume(double level) { }
        public void Dispose() => Playing = false;
    }
    private sealed class UnusedAudio : IAudioManager { public IAudioPlayer CreatePlayer(Stream stream) => throw new Exception("Device audio used the app-download stream player."); }
    private sealed class StubMediaNotificationService : IMediaNotificationService
    {
        public void UpdateMetadata(string title, string author, string thumbnailUrl, double durationSeconds) { }
        public void UpdatePlaybackStatus(bool isPlaying, double positionSeconds) { }
        public void Clear() { }
    }
    private sealed class Offline : HttpMessageHandler { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)); }
}
