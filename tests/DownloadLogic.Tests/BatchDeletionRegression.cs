using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MusicPlayer.Models;
using MusicPlayer.Services;

internal static class BatchDeletionRegression
{
    public static async Task LongFilenamesAsync()
    {
        await using var test = await Fixture.CreateAsync(longNames: true);
        var longest = test.Songs[0].FilePath;
        var oldStaging = longest + ".delete-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Move(longest, oldStaging);
            throw new Exception("The fixture no longer reproduces the old deletion name exceeding the file-name limit.");
        }
        catch (IOException)
        {
            Check(File.Exists(longest) && !File.Exists(oldStaging), "Rejected legacy staging changed the original file.");
        }
        foreach (var song in test.Songs.Take(2))
        {
            Check(Encoding.UTF8.GetByteCount(Path.GetFileName(song.FilePath) + ".delete-" + new string('a', 32)) > 255,
                "The fixture does not exercise the old multibyte/component overflow.");
            var staged = AudioFilePaths.CreateDeletionPath(song.FilePath);
            Check(Path.GetDirectoryName(staged) == Path.GetDirectoryName(song.FilePath) &&
                Encoding.UTF8.GetByteCount(Path.GetFileName(staged)) < 128,
                "Deletion still expands the title-based storage name.");
        }
        await test.Library.DeleteSongsAsync(test.Songs.Take(2));
        Check(test.Songs.Take(2).All(s => !File.Exists(s.FilePath)) && test.Library.Songs.Count == 3,
            "Existing long ASCII/Burmese filenames could not be deleted.");
        Check(!Directory.EnumerateFiles(test.Files.Root, ".delete-*").Any(), "Short deletion staging files were not cleaned up.");
        await test.CheckReloadAsync(3, 3);
    }

    public static async Task LongFilenameRecoveryAsync()
    {
        await using var test = await Fixture.CreateAsync(longNames: true);
        test.Sql("CREATE TRIGGER FailLongDelete BEFORE DELETE ON Collections BEGIN SELECT RAISE(ABORT,'Simulated delete failure'); END");
        try
        {
            await test.Library.DeleteCollectionsAsync(new[] { test.First.Id, test.Second.Id }, true);
            throw new Exception("The failed long-name batch was ignored.");
        }
        catch (SqliteException) { }
        Check(test.Songs.All(s => File.Exists(s.FilePath)) && test.Library.Songs.Count == 5 &&
            !Directory.EnumerateFiles(test.Files.Root, ".delete-*").Any(), "Rollback did not restore long original filenames.");
        await test.CheckReloadAsync(5, 3);
        var stagedPaths = new List<string>();
        foreach (var song in test.Songs.Take(2))
        {
            var staged = AudioFilePaths.CreateDeletionPath(song.FilePath);
            File.Move(song.FilePath, staged);
            stagedPaths.Add(staged);
        }
        // Simulate a process ending after staging multiple long files, before the database commit.
        await test.CheckReloadAsync(5, 3);
        Check(test.Songs.All(s => File.Exists(s.FilePath)) && stagedPaths.All(path => !File.Exists(path)),
            "Restart recovery lost long-name audio or retained its staging files.");
    }

    public static async Task SongsAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var updates = 0;
        var offUi = false;
        test.Library.QueueChanged += () => { updates++; offUi |= !MainThread.IsMainThread; };
        var unrelated = Path.Combine(test.Files.Root, "unrelated.m4a");
        await File.WriteAllTextAsync(unrelated, "Keep this unrelated file");
        await test.Library.DeleteSongsAsync(new[] { test.Songs[0], test.Songs[0],
            new Song { Id = test.Songs[1].Id, FilePath = unrelated } });
        Check(test.Library.Songs.Count == 3 && updates == 1 && !offUi, "A batch published duplicate or off-thread queue changes.");
        Check(!File.Exists(test.Songs[0].FilePath) && !File.Exists(test.Songs[1].FilePath) && File.Exists(unrelated),
            "Deletion did not resolve canonical song identities or removed an unrelated file.");
        Check(test.Songs.Skip(2).All(s => File.Exists(s.FilePath) && File.Exists(s.ThumbnailPath)), "Unselected audio or artwork was removed.");
        Check(test.Library.Collections.All(c => !c.SongPaths.Contains(test.Songs[1].FilePath)), "Shared memberships survived deletion.");
        Check(!Directory.EnumerateFiles(test.Files.Root, "*.delete-*").Any(), "Successful deletion retained staged audio.");
        await test.CheckReloadAsync(3, 3);
        await test.Library.DeleteSongsAsync(test.Library.Songs.ToArray());
        Check(test.Library.Songs.Count == 0 && test.Library.Collections.All(c => c.SongPaths.Count == 0), "Select all left songs or memberships.");
        await test.CheckReloadAsync(0, 3);
    }

    public static async Task CollectionsOnlyAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var empty = await test.Library.CreateCollectionAsync("Empty", Array.Empty<string>());
        await test.Library.DeleteCollectionsAsync(new[] { test.First.Id, test.Second.Id, test.First.Id, empty.Id, "default" }, false);
        Check(test.Library.Collections.Single().Id == test.Third.Id && test.Library.Songs.Count == 5,
            "Deleting collections removed songs or the unselected collection.");
        Check(test.Songs.All(s => File.Exists(s.FilePath) && File.Exists(s.ThumbnailPath)), "Collection-only deletion removed audio or covers.");
        Check(test.Library.GetCollectionSongs(test.Third.Id).Count() == 2 && test.Library.GetCollectionSongs(null).Count() == 5,
            "Collection-only deletion changed shared membership or All downloads.");
        await test.CheckReloadAsync(5, 1);
    }

    public static async Task CollectionsAndSongsAsync()
    {
        await using var test = await Fixture.CreateAsync();
        await test.Library.DeleteCollectionsAsync(new[] { test.First.Id, test.Second.Id }, true);
        Check(test.Library.Songs.Count == 2 && test.Library.Collections.Single().Id == test.Third.Id,
            "Deleting overlapping collections did not delete the union of their songs exactly once.");
        Check(test.Songs.Take(3).All(s => !File.Exists(s.FilePath) && !File.Exists(s.ThumbnailPath)), "Selected downloads or covers survived deletion.");
        Check(test.Songs.Skip(3).All(s => File.Exists(s.FilePath)), "An unselected song was deleted.");
        Check(test.Library.GetCollectionSongs(test.Third.Id).Single().Id == test.Songs[3].Id,
            "Other collections retained a deleted shared song or lost an unrelated member.");
        await test.CheckReloadAsync(2, 1);
    }

    public static async Task RollbackAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var updates = 0;
        test.Library.QueueChanged += () => updates++;
        test.Sql("CREATE TRIGGER FailBatch BEFORE DELETE ON Collections BEGIN SELECT RAISE(ABORT,'Simulated collection delete failure'); END");
        try
        {
            await test.Library.DeleteCollectionsAsync(new[] { test.First.Id, test.Second.Id }, true);
            throw new Exception("A failed collection delete was ignored.");
        }
        catch (SqliteException) { }
        Check(test.Library.Songs.Count == 5 && test.Library.Collections.Count == 3 && updates == 0,
            "A failed batch published partial state.");
        Check(test.Songs.All(s => File.Exists(s.FilePath) && File.Exists(s.ThumbnailPath)) &&
            !Directory.EnumerateFiles(test.Files.Root, "*.delete-*").Any(), "Rollback failed to restore all staged audio.");
        Check(test.Library.GetCollectionSongs(test.First.Id).Count() == 2, "Rollback lost memberships.");
        await test.CheckReloadAsync(5, 3);
        test.Sql("DROP TRIGGER FailBatch");
        await test.Library.DeleteCollectionsAsync(new[] { test.First.Id, test.Second.Id }, true);
        await test.CheckReloadAsync(2, 1);
    }

    public static async Task MembershipsAsync()
    {
        await using var test = await Fixture.CreateAsync();
        test.Sql("CREATE TRIGGER FailMembership BEFORE DELETE ON CollectionSongs WHEN OLD.SongId='" + test.Songs[1].Id + "' BEGIN SELECT RAISE(ABORT,'Simulated membership failure'); END");
        try
        {
            await test.Library.RemoveSongsFromCollectionAsync(test.First.Id, test.Songs.Take(2).Select(s => s.FilePath));
            throw new Exception("A failed membership batch was ignored.");
        }
        catch (SqliteException) { }
        Check(test.Library.GetCollectionSongs(test.First.Id).Count() == 2, "Removing memberships committed a partial batch.");
        test.Sql("DROP TRIGGER FailMembership");
        await test.Library.RemoveSongsFromCollectionAsync(test.First.Id, test.Songs.Take(2).Select(s => s.FilePath));
        Check(!test.Library.GetCollectionSongs(test.First.Id).Any() && test.Library.GetCollectionSongs(test.Second.Id).Count() == 2,
            "Removing selected members changed another collection.");
        Check(test.Songs.All(s => File.Exists(s.FilePath)) && test.Library.Songs.Count == 5, "Removing memberships deleted downloads.");
        await test.CheckReloadAsync(5, 3);
    }

    public static async Task SnapshotAndUiAsync()
    {
        await using var test = await Fixture.CreateAsync();
        var confirmed = test.Library.GetCollectionSongs(test.First.Id).Select(s => s.Id).ToArray();
        await test.Library.AddSongsToCollectionAsync(test.First.Id, new[] { test.Songs[4].FilePath });
        await test.Library.DeleteCollectionsAsync(new[] { test.First.Id }, true, confirmed);
        Check(File.Exists(test.Songs[4].FilePath) && test.Library.Songs.Contains(test.Songs[4]),
            "A song added after the confirmation preview was deleted without being included in that preview.");

        using var db = new SqliteConnection($"Data Source={Path.Combine(test.Files.Root, "library.db")};Pooling=False");
        db.Open();
        using var blocker = db.BeginTransaction();
        var deletion = MainThread.InvokeOnMainThreadAsync(() => test.Library.DeleteSongsAsync(test.Library.Songs.ToArray()));
        try
        {
            await Task.Delay(100);
            await MainThread.InvokeOnMainThreadAsync(() => { }).WaitAsync(TimeSpan.FromSeconds(2));
            Check(!deletion.IsCompleted && test.Library.Songs.Count == 3, "A blocked batch froze the UI or published before commit.");
        }
        finally { blocker.Rollback(); await deletion.WaitAsync(TimeSpan.FromSeconds(12)); }
        Check(test.Library.Songs.Count == 0, "The batch did not complete after the database unlocked.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Fixture : IAsyncDisposable
    {
        public DownloadCase Files { get; } = new();
        private readonly HttpClient _http = new(new Offline());
        public LibraryService Library { get; private set; } = default!;
        public List<Song> Songs { get; } = new();
        public MusicCollection First { get; private set; } = default!;
        public MusicCollection Second { get; private set; } = default!;
        public MusicCollection Third { get; private set; } = default!;
        public static async Task<Fixture> CreateAsync(bool longNames = false)
        {
            var test = new Fixture();
            FileSystem.AppDataDirectory = test.Files.Root;
            test.Library = new LibraryService(new CoverArtService(test._http, NullLogger<CoverArtService>.Instance));
            await test.Library.LoadLibraryAsync();
            for (var i = 0; i < 5; i++)
            {
                var name = longNames && i == 0 ? new string('a', 247) + ".m4a"
                    : longNames && i == 1 ? new string('\u1000', 60) + "-jNQXAC9IVRw-" + Guid.NewGuid().ToString("N") + ".m4a"
                    : $"track{i}.m4a";
                var song = new Song { Title = $"Track {i}", FilePath = Path.Combine(test.Files.Root, name), ThumbnailDataUrl = ArtworkRegression.DataUrl };
                await File.WriteAllTextAsync(song.FilePath, "audio " + i);
                await test.Library.AddSongAsync(song);
                test.Songs.Add(song);
            }
            test.First = await test.Library.CreateCollectionAsync("First", test.Songs.Take(2).Select(s => s.FilePath));
            test.Second = await test.Library.CreateCollectionAsync("Second", test.Songs.Skip(1).Take(2).Select(s => s.FilePath));
            test.Third = await test.Library.CreateCollectionAsync("Third", new[] { test.Songs[1].FilePath, test.Songs[3].FilePath });
            await test.Library.RefreshArtworkAsync();
            return test;
        }
        public void Sql(string sql)
        {
            using var db = new SqliteConnection($"Data Source={Path.Combine(Files.Root, "library.db")};Pooling=False");
            db.Open(); using var command = db.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
        }
        public async Task CheckReloadAsync(int songs, int collections)
        {
            var reload = new LibraryService(new CoverArtService(_http, NullLogger<CoverArtService>.Instance));
            await reload.LoadLibraryAsync(); await reload.RefreshArtworkAsync();
            Check(reload.Songs.Count == songs && reload.Collections.Count == collections, "Batch changes did not survive restart.");
        }
        public async ValueTask DisposeAsync() { await Library.RefreshArtworkAsync(); _http.Dispose(); Files.Dispose(); }
    }
    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
