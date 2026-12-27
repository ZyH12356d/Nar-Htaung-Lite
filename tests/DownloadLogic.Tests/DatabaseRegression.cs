using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Models;
using MusicPlayer.Services;

internal static class DatabaseRegression
{
    public static async Task ReleaseUpgradeAsync()
    {
        using var files = new DownloadCase();
        var database = new LibraryDatabase(files.Root);
        await database.LoadAsync();
        var song = new Song { Title = "Keep my download", Author = "Artist", VideoId = "jNQXAC9IVRw", FilePath = Path.Combine(files.Root, "saved.m4a") };
        await File.WriteAllTextAsync(song.FilePath, "original downloaded audio");
        song.ThumbnailPath = await ArtworkFiles.WriteAsync(files.Root, song,
            new CoverArt(Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]), "image/png"));
        var cover = await File.ReadAllBytesAsync(song.ThumbnailPath);
        await database.SaveSongAsync(song);
        var collection = new MusicCollection { Name = "My favorites", SongPaths = new() { song.FilePath } };
        await database.CreateCollectionAsync(collection);
        // Simulate the shipped v2 layout with a DDL conflict at the last migration step.
        using (var db = Open(files.Root))
        using (var schema = db.CreateCommand())
        {
            schema.CommandText = """
                ALTER TABLE Songs DROP COLUMN FavoriteAt;
                ALTER TABLE Songs DROP COLUMN LastPlayedAt;
                ALTER TABLE Songs DROP COLUMN DurationMs;
                PRAGMA user_version=2;
                """;
            schema.ExecuteNonQuery();
            try
            {
                await new LibraryDatabase(files.Root).LoadAsync();
                throw new Exception("The deliberately conflicting migration succeeded.");
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 1) { }
            schema.CommandText = "PRAGMA user_version;";
            Check((long)schema.ExecuteScalar()! == 2, "A failed migration advanced the schema version.");
            schema.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Songs') WHERE name IN ('FavoriteAt','LastPlayedAt','DurationMs')";
            Check((long)schema.ExecuteScalar()! == 0, "A failed migration left partial listening columns.");
            schema.CommandText = "DROP TABLE PlaybackSession;";
            schema.ExecuteNonQuery();
        }
        // An upgrade must keep the existing SQLite library, rather than importing stale backups.
        await File.WriteAllTextAsync(Path.Combine(files.Root, "songs_cache.json"), "broken old cache");
        await File.WriteAllTextAsync(Path.Combine(files.Root, "collections.json"), "broken old collections");
        for (var launch = 0; launch < 2; launch++)
        {
            var upgraded = await new LibraryDatabase(files.Root).LoadAsync();
            var saved = upgraded.Songs.Single();
            Check(saved.Id == song.Id && saved.Title == song.Title && saved.VideoId == song.VideoId &&
                saved.ThumbnailRevision == song.ThumbnailRevision, "An app upgrade replaced existing song metadata.");
            Check(upgraded.Collections.Single().Id == collection.Id && upgraded.Collections.Single().SongPaths.Single() == song.FilePath,
                "An app upgrade lost collection membership.");
            Check(await File.ReadAllTextAsync(song.FilePath) == "original downloaded audio" &&
                (await File.ReadAllBytesAsync(saved.ThumbnailPath)).SequenceEqual(cover), "An app upgrade changed saved audio or artwork.");
        }
    }

    public static async Task LegacyRelocationAsync()
    {
        using var files = new DownloadCase();
        var previousRoot = Path.Combine(files.Root, "previous-install");
        var previousPath = Path.Combine(previousRoot, "legacy-jNQXAC9IVRw-0123456789abcdef0123456789abcdef.m4a");
        var restoredPath = Path.Combine(files.Root, Path.GetFileName(previousPath));
        await File.WriteAllTextAsync(restoredPath, "restored audio");
        var song = new Song { Title = "Legacy favorite", FilePath = previousPath, ThumbnailDataUrl = ArtworkRegression.DataUrl };
        var collection = new MusicCollection { Name = "Restored favorites", SongPaths = new() { previousPath } };
        var songsJson = JsonSerializer.Serialize(new[] { song });
        var collectionsJson = JsonSerializer.Serialize(new[] { collection });
        await File.WriteAllTextAsync(Path.Combine(files.Root, "songs_cache.json"), songsJson);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "collections.json"), collectionsJson);

        var restored = await new LibraryDatabase(files.Root).LoadAsync();
        Check(restored.Songs.Single().Id == song.Id && restored.Songs.Single().FilePath == restoredPath &&
            restored.Songs.Single().VideoId == "jNQXAC9IVRw" && File.Exists(restored.Songs.Single().ThumbnailPath),
            "Legacy migration discarded a download whose saved absolute path changed.");
        Check(restored.Collections.Single().Id == collection.Id && restored.Collections.Single().SongPaths.Single() == restoredPath,
            "Legacy path repair lost collection membership.");
        Check(await File.ReadAllTextAsync(Path.Combine(files.Root, "songs_cache.json")) == songsJson &&
            await File.ReadAllTextAsync(Path.Combine(files.Root, "collections.json")) == collectionsJson, "Migration changed recovery copies.");
    }

    public static Task DatabaseRelocationAsync() => DatabaseRelocationAsync(shortDeletionNames: false);
    public static Task ShortDeletionRelocationAsync() => DatabaseRelocationAsync(shortDeletionNames: true);

    private static async Task DatabaseRelocationAsync(bool shortDeletionNames)
    {
        using var files = new DownloadCase();
        var database = new LibraryDatabase(files.Root);
        await database.LoadAsync();
        var previousRoot = Path.Combine(files.Root, "previous-install");
        var song = new Song { Title = "Restored favorite", VideoId = "jNQXAC9IVRw", FilePath = Path.Combine(previousRoot, "saved.m4a") };
        var restoredPath = Path.Combine(files.Root, "saved.m4a");
        // Also cover an interrupted deletion whose staged file was restored with the backup.
        var staged = shortDeletionNames ? AudioFilePaths.CreateDeletionPath(restoredPath)
            : restoredPath + ".delete-" + Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(staged, "restored audio");
        var cover = await ArtworkFiles.WriteAsync(files.Root, song,
            new CoverArt(Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]), "image/png"));
        song.ThumbnailPath = Path.Combine(ArtworkFiles.DirectoryPath(previousRoot), Path.GetFileName(cover));
        await database.SaveSongAsync(song);
        var collection = new MusicCollection { Name = "Keep", SongPaths = new() { song.FilePath } };
        await database.CreateCollectionAsync(collection);

        for (var launch = 0; launch < 2; launch++)
        {
            var restored = await new LibraryDatabase(files.Root).LoadAsync();
            Check(restored.Songs.Single().Id == song.Id && restored.Songs.Single().FilePath == restoredPath &&
                restored.Songs.Single().ThumbnailPath == cover && restored.Songs.Single().ThumbnailRevision == song.ThumbnailRevision,
                "SQLite path repair lost a song or its cached cover.");
            Check(restored.Collections.Single().Id == collection.Id && restored.Collections.Single().SongPaths.Single() == restoredPath,
                "SQLite path repair lost collection membership.");
        }
        Check(await File.ReadAllTextAsync(restoredPath) == "restored audio" && !File.Exists(staged), "Restored staged audio was not recovered.");
    }

    public static async Task RelocationRollbackAsync()
    {
        using var files = new DownloadCase();
        var database = new LibraryDatabase(files.Root);
        await database.LoadAsync();
        var songs = Enumerable.Range(0, 2).Select(i => new Song { Title = $"Track {i}",
            FilePath = Path.Combine(files.Root, $"previous-install-{i}", "same-name.m4a") }).ToArray();
        foreach (var song in songs) await database.SaveSongAsync(song);
        var restoredPath = Path.Combine(files.Root, "same-name.m4a");
        await File.WriteAllTextAsync(restoredPath, "preserve audio");
        try { await database.LoadAsync(); throw new Exception("Conflicting restored paths were silently merged."); }
        catch (SqliteException) { }
        using var db = Open(files.Root);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT FilePath FROM Songs ORDER BY Title";
        using var reader = command.ExecuteReader();
        foreach (var song in songs)
            Check(reader.Read() && reader.GetString(0) == song.FilePath, "Failed path migration changed or deleted catalog records.");
        Check(await File.ReadAllTextAsync(restoredPath) == "preserve audio", "Failed path migration changed downloaded audio.");
    }

    public static async Task NewerSchemaAsync()
    {
        using var files = new DownloadCase();
        var database = new LibraryDatabase(files.Root);
        await database.LoadAsync();
        var song = new Song { Title = "Future library", FilePath = Path.Combine(files.Root, "future.m4a") };
        await File.WriteAllTextAsync(song.FilePath, "preserve audio");
        await database.SaveSongAsync(song);
        using (var db = Open(files.Root))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "PRAGMA user_version=99";
            command.ExecuteNonQuery();
        }
        try { await database.LoadAsync(); throw new Exception("A newer library schema was silently reset."); }
        catch (IOException) { }
        using var preserved = Open(files.Root);
        using var check = preserved.CreateCommand();
        check.CommandText = "PRAGMA user_version";
        Check((long)check.ExecuteScalar()! == 99, "An older app downgraded the schema.");
        check.CommandText = "SELECT Id FROM Songs";
        Check((string)check.ExecuteScalar()! == song.Id && await File.ReadAllTextAsync(song.FilePath) == "preserve audio",
            "An older app discarded a newer library or its audio.");
    }

    public static async Task MigrationAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        var explicitId = new Song { Title = "Original", Author = "Artist", FilePath = Path.Combine(files.Root, "original.m4a"), VideoId = "aqz-KE-bpKQ", ThumbnailDataUrl = ArtworkRegression.DataUrl };
        var inferred = new Song { Title = "Older track", FilePath = Path.Combine(files.Root, $"older-jNQXAC9IVRw-{Guid.NewGuid():N}.m4a"), ThumbnailDataUrl = ArtworkRegression.DataUrl };
        var missing = new Song { Title = "Missing", FilePath = Path.Combine(files.Root, "missing.m4a") };
        await File.WriteAllTextAsync(explicitId.FilePath, "audio");
        await File.WriteAllTextAsync(inferred.FilePath, "audio");
        var legacy = JsonSerializer.Serialize(new[] { explicitId, inferred, missing });
        var collection = new MusicCollection { Name = "Night drive", SongPaths = new() { explicitId.FilePath, inferred.FilePath, missing.FilePath } };
        var legacyCollections = JsonSerializer.Serialize(new[] { collection });
        await File.WriteAllTextAsync(Path.Combine(files.Root, "songs_cache.json"), legacy);
        await File.WriteAllTextAsync(Path.Combine(files.Root, "collections.json"), legacyCollections);
        using var http = Offline();
        var library = await LoadAsync(http);
        Check(library.Songs.Count == 2 && library.Songs[0].VideoId == explicitId.VideoId && library.Songs[1].VideoId == "jNQXAC9IVRw", "Source IDs or legacy order were lost.");
        Check(library.Songs.All(s => s.ThumbnailDataUrl.Length == 0 && File.Exists(s.ThumbnailPath)), "Image payloads remain in catalog memory.");
        Check(library.GetCollectionSongs(collection.Id).Count() == 2, "Collection membership was not migrated.");
        Check(await File.ReadAllTextAsync(Path.Combine(files.Root, "songs_cache.json")) == legacy &&
            await File.ReadAllTextAsync(Path.Combine(files.Root, "collections.json")) == legacyCollections, "Legacy recovery copies were modified.");

        var original = library.Songs[0];
        await library.DeleteSongAsync(library.Songs[1]);
        var reloaded = await LoadAsync(http);
        Check(reloaded.Songs.Single().Id == original.Id && reloaded.Songs.Single().VideoId == explicitId.VideoId, "Song identity did not survive restart.");
        Check(reloaded.Collections.Single().Id == collection.Id && reloaded.GetCollectionSongs(collection.Id).Count() == 1, "Old JSON was reimported or memberships were lost.");
        using var db = Open(files.Root);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT sqlite_version()";
        Check(Version.Parse((string)command.ExecuteScalar()!) >= new Version(3, 50, 2), "The bundled SQLite engine is outdated.");
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('Songs') WHERE name='ThumbnailDataUrl'";
        Check((long)command.ExecuteScalar()! == 0, "Base64 artwork is stored in SQLite.");
    }

    public static async Task ExistingCoverMigrationAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        var song = new Song { FilePath = Path.Combine(files.Root, "old.m4a"), Title = "Older cached cover", VideoId = "jNQXAC9IVRw" };
        await File.WriteAllTextAsync(song.FilePath, "audio");
        song.ThumbnailPath = await ArtworkFiles.WriteAsync(files.Root, song, new CoverArt(Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]), "image/png"));
        song.ThumbnailRevision = 0;
        await File.WriteAllTextAsync(Path.Combine(files.Root, "songs_cache.json"), JsonSerializer.Serialize(new[] { song }));
        using var http = new HttpClient(new Handler(_ => throw new Exception("Existing artwork should migrate without network access.")));
        var library = await LoadAsync(http);
        Check(library.Songs.Single().ThumbnailRevision > 0 && File.Exists(library.Songs.Single().ThumbnailPath),
            "An existing legacy cover was not normalized and versioned.");
    }

    public static async Task RollbackMigrationAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        var songs = Enumerable.Range(0, 2).Select(i => new Song { Id = "duplicate", Title = $"Track {i}", FilePath = Path.Combine(files.Root, $"{i}.m4a"), ThumbnailDataUrl = ArtworkRegression.DataUrl }).ToList();
        foreach (var song in songs) await File.WriteAllTextAsync(song.FilePath, "audio");
        var legacy = JsonSerializer.Serialize(songs);
        var cache = Path.Combine(files.Root, "songs_cache.json");
        await File.WriteAllTextAsync(cache, legacy);
        using var http = Offline();
        try { await LoadAsync(http); throw new Exception("Invalid migration unexpectedly committed."); }
        catch (SqliteException) { }
        using (var db = Open(files.Root))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "SELECT COUNT(*) FROM Songs";
            Check((long)command.ExecuteScalar()! == 0, "A failed migration committed partial songs.");
            command.CommandText = "SELECT COUNT(*) FROM Metadata WHERE Key='songs_migrated'";
            Check((long)command.ExecuteScalar()! == 0, "A failed migration was marked complete.");
        }
        Check(await File.ReadAllTextAsync(cache) == legacy, "A failed migration damaged recovery data.");
        songs[1].Id = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(songs));
        Check((await LoadAsync(http)).Songs.Count == 2, "Migration could not recover after correcting legacy data.");
    }

    public static async Task WriteRollbackAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        using var http = Offline();
        var library = await LoadAsync(http);
        var song = new Song { Title = "Saved", FilePath = Path.Combine(files.Root, "saved.m4a"), ThumbnailDataUrl = ArtworkRegression.DataUrl, VideoId = "jNQXAC9IVRw" };
        await File.WriteAllTextAsync(song.FilePath, "audio");
        await library.AddSongAsync(song);
        var collection = await library.CreateCollectionAsync("Keep", new[] { song.FilePath });
        using (var db = Open(files.Root))
        using (var command = db.CreateCommand())
        {
            command.CommandText = "CREATE TRIGGER BlockDelete BEFORE DELETE ON Songs BEGIN SELECT RAISE(ABORT,'Simulated write failure'); END";
            command.ExecuteNonQuery();
        }
        try { await library.DeleteSongAsync(song); throw new Exception("The failed delete was ignored."); }
        catch (SqliteException) { }
        Check(File.Exists(song.FilePath) && library.Songs.Contains(song) && library.GetCollectionSongs(collection.Id).Contains(song), "A failed delete lost audio or published unsaved state.");

        // Simulate the app exiting between staging an audio deletion and committing its database row.
        var staged = song.FilePath + ".delete-" + Guid.NewGuid().ToString("N");
        File.Move(song.FilePath, staged);
        var restored = await LoadAsync(http);
        Check(File.Exists(song.FilePath) && restored.Songs.Count == 1 && !File.Exists(staged), "An interrupted deletion was not recovered.");
    }

    public static async Task UiThreadAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        using var http = Offline();
        var library = await LoadAsync(http);
        using var blocker = Open(files.Root);
        using var transaction = blocker.BeginTransaction();
        var save = MainThread.InvokeOnMainThreadAsync(async () => { await library.CreateCollectionAsync("After unlock", Array.Empty<string>()); });
        try
        {
            await Task.Delay(100);
            await MainThread.InvokeOnMainThreadAsync(() => { }).WaitAsync(TimeSpan.FromSeconds(2));
            Check(!save.IsCompleted && library.Collections.Count == 0, "A pending database write blocked the UI or published uncommitted data.");
        }
        finally
        {
            transaction.Rollback();
            await save.WaitAsync(TimeSpan.FromSeconds(12));
        }
        Check(library.Collections.Count == 1, "The database write did not complete after the lock was released.");
    }

    public static async Task ArtworkDoesNotReplaceQueueAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        var path = Path.Combine(files.Root, "track.m4a");
        await File.WriteAllTextAsync(path, "audio");
        await File.WriteAllTextAsync(Path.Combine(files.Root, "songs_cache.json"), JsonSerializer.Serialize(new[] { new Song { Title = "Track", FilePath = path, VideoId = "jNQXAC9IVRw" } }));
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async _ =>
        {
            await release.Task;
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1])) };
        }));
        var library = new LibraryService(new CoverArtService(http, NullLogger<CoverArtService>.Instance));
        await library.LoadLibraryAsync();
        var queueChanges = 0;
        var coverChanges = 0;
        library.QueueChanged += () => queueChanges++;
        library.ArtworkUpdated += _ => coverChanges++;
        release.SetResult();
        await library.RefreshArtworkAsync();
        Check(queueChanges == 0 && coverChanges == 1 && File.Exists(library.Songs.Single().ThumbnailPath), "Artwork repair rebuilt the queue or failed to save its cover.");
        var song = library.Songs.Single();
        var previousSource = song.ArtworkSource;
        File.Delete(song.ThumbnailPath);
        await library.RefreshArtworkAsync();
        Check(queueChanges == 0 && coverChanges == 2 && song.ArtworkSource != previousSource,
            "A repaired cover kept its stale URL or rebuilt the queue.");
    }

    public static async Task CoverServingAsync()
    {
        using var files = new DownloadCase();
        FileSystem.AppDataDirectory = files.Root;
        using var http = Offline();
        var library = await LoadAsync(http);
        var song = new Song { FilePath = Path.Combine(files.Root, "audio.m4a") };
        await library.CacheArtworkAsync(song, new CoverArt(Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]), "image/png"));
        var provider = new ArtworkFileProvider(files.Root);
        Check(provider.GetFileInfo(song.ArtworkSource.Split('?')[0]).Exists, "A cached cover cannot be served offline.");
        using (var stream = provider.GetFileInfo(song.ArtworkSource.Split('?')[0]).CreateReadStream())
            Check(stream.Length > 0, "The cover stream is empty.");
        foreach (var name in new[] { "library.db", "../library.db", "artwork/../library.db", "artwork/%2e%2e/library.db", "artwork/audio.m4a" })
            Check(!provider.GetFileInfo(name).Exists, "The cover provider exposed private app files.");
    }

    public static async Task LargeLibrariesAsync()
    {
        foreach (var count in new[] { 100, 500, 1000 })
        {
            using var files = new DownloadCase();
            FileSystem.AppDataDirectory = files.Root;
            var cover = Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]);
            var padded = new byte[8192];
            cover.CopyTo(padded, 0);
            var dataUrl = "data:image/png;base64," + Convert.ToBase64String(padded);
            var songs = Enumerable.Range(0, count).Select(i => new Song
            {
                Title = $"Track {i:0000}", Author = $"Artist {i % 25}", VideoId = $"TEST{i:0000000}",
                FilePath = Path.Combine(files.Root, $"track{i}.m4a"), ThumbnailDataUrl = dataUrl
            }).ToList();
            foreach (var song in songs) await File.WriteAllTextAsync(song.FilePath, "audio");
            var cache = Path.Combine(files.Root, "songs_cache.json");
            await File.WriteAllTextAsync(cache, JsonSerializer.Serialize(songs));
            using var http = Offline();
            var watch = Stopwatch.StartNew();
            var library = await LoadAsync(http);
            var migrationMs = watch.ElapsedMilliseconds;
            var selected = songs.Where((_, i) => i % 10 == 0).Select(s => s.FilePath).ToList();
            var collection = await library.CreateCollectionAsync("Every tenth", selected);
            watch.Restart();
            var restored = await LoadAsync(http);
            var loadMs = watch.ElapsedMilliseconds;
            Check(restored.Songs.Count == count && restored.GetCollectionSongs(collection.Id).Count() == selected.Count, "A large catalog lost tracks or collection membership.");
            Check(restored.Songs.All(s => s.ThumbnailDataUrl.Length == 0 && s.VideoId.Length == 11), "Large catalog records retain image payloads or lost source IDs.");
            Check(new FileInfo(Path.Combine(files.Root, "library.db")).Length < 3 * 1024 * 1024, "The metadata database grew with image payloads.");
            Console.WriteLine($"  Desktop catalog fixture: {count} songs; migration {migrationMs} ms; reload {loadMs} ms; DB {new FileInfo(Path.Combine(files.Root, "library.db")).Length / 1024} KiB.");
        }
    }

    private static async Task<LibraryService> LoadAsync(HttpClient http)
    {
        var library = new LibraryService(new CoverArtService(http, NullLogger<CoverArtService>.Instance));
        await library.LoadLibraryAsync();
        await library.RefreshArtworkAsync();
        return library;
    }
    private static SqliteConnection Open(string root)
    {
        var db = new SqliteConnection($"Data Source={Path.Combine(root, "library.db")};Foreign Keys=True;Pooling=False");
        db.Open();
        return db;
    }
    private static HttpClient Offline() => new(new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))));
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }
}
