using System.Collections.Concurrent;
using MusicPlayer.Services;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;

internal static class DiscoveryRegression
{
    public static async Task RunAsync()
    {
        const string myanmar = "PLDiscoveryMyanmar01";
        const string global = "PLDiscoveryGlobal0001";
        const string weekly = "PLDiscoveryWeekly0001";
        var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 6, 17, 29, 0, TimeSpan.Zero) };
        var publishedWeek = new DateOnly(2026, 11, 30);
        var weeklySize = 25;
        var generation = "WEEK";
        var online = true;
        var requests = new ConcurrentDictionary<string, int>();
        var root = Path.Combine(Path.GetTempPath(), "nhl-discovery-" + Guid.NewGuid().ToString("N"));

        DiscoveryService CreateService() => new(root, new(myanmar, global, weekly), ReadAsync, () => online, clock);
        Task<PlaylistReadResult> ReadAsync(PlaylistId id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            requests.AddOrUpdate(id.Value, 1, (_, count) => count + 1);
            var (prefix, count) = id.Value switch
            {
                myanmar => ("MYAN", 8),
                global => ("GLOB", 8),
                _ => (generation, weeklySize)
            };
            var playlist = new Playlist(id, prefix, null, $"Week of {publishedWeek:yyyy-MM-dd}", count, []);
            var videos = Enumerable.Range(1, count).Select(index => new PlaylistVideo(id, $"{prefix}{index:0000000}",
                $"{prefix} track {index}", new Author(default, "Test artist"), null, [])).ToList();
            if (id.Value == myanmar) videos.Add(new PlaylistVideo(id, "WEEK0000001", "Also in weekly picks",
                new Author(default, "Test artist"), null, []));
            if (id.Value == global) videos.Add(new PlaylistVideo(id, "MYAN0000001", "Also in Myanmar pool",
                new Author(default, "Test artist"), null, []));
            return Task.FromResult(new PlaylistReadResult(playlist, videos, false, 0));
        }

        try
        {
            var unconfigured = new DiscoveryService(root, new(null, null, null),
                (_, _) => throw new InvalidOperationException("An unconfigured build should not request a playlist."),
                () => true, clock);
            var empty = await unconfigured.LoadAsync(default);
            Check(empty.Weekly is null && empty.ForYou.Length == 0, "The service returned tracks without a YouTube playlist.");

            var service = CreateService();
            var first = await service.LoadAsync(default);
            Check(first.Weekly?.Week == publishedWeek && first.Weekly.Tracks.Length == 25, "The first weekly edition did not load.");
            Check(first.ForYou.Length == 10 && first.ForYou.Select(track => track.Id).Distinct().Count() == 10 &&
                first.ForYou.All(track => !track.Id.StartsWith("WEEK")),
                "The rotation included duplicates or a track already in Weekly Picks.");
            Check(first.ForYou.Take(4).Select(track => track.Id[..4]).SequenceEqual(new[] { "MYAN", "GLOB", "MYAN", "GLOB" }),
                "The two pools did not alternate.");
            Check(first.Weekly!.Tracks[0].ToVideo().Id.Value == "WEEK0000001", "The cached track lost its download identity.");

            generation = "NEXT";
            var excluded = new HashSet<string> { first.ForYou[0].Id };
            var restarted = await CreateService().LoadAsync(default, excluded);
            Check(requests.Values.Sum() == 3 && restarted.Weekly?.Tracks[0].Id == "WEEK0000001",
                "An app restart ignored the cached weekly edition or replayed fresh pool requests.");
            Check(restarted.ForYou.SequenceEqual(first.ForYou),
                "The five-minute selection changed during an app restart.");

            clock.Now = clock.Now.AddMinutes(1);
            var awaitingPublication = await service.LoadAsync(default, excluded);
            Check(requests[weekly] == 2 && awaitingPublication.Weekly?.Week == publishedWeek,
                "Myanmar midnight did not trigger a refresh or the old edition disappeared.");
            Check(awaitingPublication.ForYou.SequenceEqual(first.ForYou),
                "A Home revisit within five minutes changed the suggestions.");

            clock.Now = clock.Now.AddMinutes(4);
            Check(requests.Values.Sum() == 4, "A cache expiry scheduled a background fetch.");
            var reshuffled = await service.LoadAsync(default, excluded);
            Check(reshuffled.ForYou.Length == 10 && reshuffled.ForYou.All(track => !excluded.Contains(track.Id)) &&
                requests.Values.Sum() == 4,
                "The next visit after five minutes did not use the cached pools and current exclusions.");

            publishedWeek = publishedWeek.AddDays(7);
            weeklySize = 24;
            clock.Now = clock.Now.AddMinutes(15);
            Check((await service.LoadAsync(default)).Weekly?.Tracks.Length == 25,
                "An incomplete edition replaced the published 25 picks.");

            weeklySize = 25;
            clock.Now = clock.Now.AddMinutes(15);
            var next = await service.LoadAsync(default);
            Check(next.Weekly?.Week == publishedWeek && next.Weekly.Tracks[0].Id == "NEXT0000001",
                "The new published edition did not replace the previous week.");

            var preview = new DiscoveryService(Path.Combine(root, "public"), new(null, null, weekly, false),
                ReadAsync, () => true, clock);
            publishedWeek = publishedWeek.AddDays(-7);
            weeklySize = 35;
            var publicEdition = await preview.LoadAsync(default);
            Check(publicEdition.Weekly?.Tracks.Length == 25 && publicEdition.Weekly.Tracks[^1].Id == "NEXT0000025",
                "The public weekly source did not keep the first 25 tracks in playlist order.");

            online = false;
            var beforeOffline = requests.Values.Sum();
            var offline = await CreateService().LoadAsync(default);
            Check(offline.ForYou.Length == 0 && offline.Weekly?.Tracks[0].Id == "NEXT0000001" &&
                requests.Values.Sum() == beforeOffline,
                "Home did not reuse the saved weekly edition offline.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private sealed class TestClock : TimeProvider
    {
        public required DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
