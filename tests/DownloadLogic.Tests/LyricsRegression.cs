using System.Net;
using System.Text;
using System.Text.Json;
using MusicPlayer.Models;
using MusicPlayer.Services;

internal static class LyricsRegression
{
    public static Task TimingAsync()
    {
        var lines = LrcParser.Parse("[ar:Fixture]\n[offset:-500]\n[00:02.5][00:10.050] မိုးရေ\n[00:01.00]First\n[00:04.000]\n[00:04.000]Second voice\n[bad]ignore\n[00:70.00]ignore\n[00:06.25]<00:06.25>Word <00:07.00>timing");
        Check(lines.Count == 5 && lines[0].Seconds == 0.5 && lines[1].Seconds == 2 && lines[^1].Seconds == 9.55, "LRC fractions, multiple timestamps, offsets, or sorting failed.");
        Check(lines[2].Text.Contains("Second voice") && lines[3].Text == "Word timing", "Simultaneous vocals or enhanced timestamps rendered incorrectly.");
        Check(LrcParser.ActiveIndex(lines, 0) == -1 && LrcParser.ActiveIndex(lines, 2) == 1, "The intro or exact boundary highlights the wrong line.");
        Check(LrcParser.ActiveIndex(lines, 4, 2) == 1 && LrcParser.ActiveIndex(lines, 0.5) == 0, "Delay or seeking backwards selects the wrong line.");
        Check(LrcParser.ActiveIndex(Array.Empty<LyricLine>(), 10) == -1, "Plain/instrumental lyrics became timed.");
        return Task.CompletedTask;
    }

    public static Task MatchingAsync()
    {
        var collaboration = LyricsMatching.Identify("G Fatt x Floke Rose - ကြယ်တွေဆီခရီး (Official Lyric Video)", "Music Channel");
        var song = Record(1, "ကြယ်တွေဆီခရီး", "Floke Rose & G Fatt", 243);
        Check(LyricsMatching.Rank(new[] { song }, collaboration, 244).Single().CanAutoMatch, "Collaborations or Burmese titles did not match.");
        var band = LyricsMatching.Identify("Idiots - မလိုတော့ဘူး", "Idiots Official");
        Check(LyricsMatching.Rank(new[] { Record(2, "မလိုတော့ဘူး", "Idiots", 200) }, band, 200).Single().CanAutoMatch, "Band/title parsing failed.");
        var missingArtist = LyricsMatching.Identify("Ma Shi Ma Phit (Official Music Video)", "Unknown artist");
        Check(!LyricsMatching.Rank(new[] { Record(3, "Ma Shi Ma Phit", "Someone", 200) }, missingArtist, 200).Single().CanAutoMatch, "An absent artist was guessed from duration.");
        var credits = LyricsMatching.Identify("Ma Shi Ma Phit (Official Music Video)", "Uploader", "Provided to YouTube by Fixture\n\nMa Shi Ma Phit · Artist One\n\nAlbum");
        Check(LyricsMatching.Rank(new[] { Record(4, "Ma Shi Ma Phit", "Artist One", 200) }, credits, 200).Single().CanAutoMatch, "Structured description credits were ignored.");
        var original = LyricsMatching.Identify("Song (Official Audio)", "Artist - Topic");
        var candidates = LyricsMatching.Rank(new[] { Record(5, "Song", "Other", 200), Record(6, "Song", "Artist", 210), Record(7, "Song (Live)", "Artist", 200), Record(8, "Song", "Artist", 200) }, original, 200);
        Check(candidates[0].Record.Id == 8 && candidates.Count(c => c.CanAutoMatch) == 1, "Wrong artist, video intro, or live version was auto-selected.");
        Check(!LyricsMatching.Rank(new[] { Record(9, "Song", "Artist", 200) }, original, 0).Single().CanAutoMatch, "Unknown playback duration produced an automatic match.");
        Check(LyricsMatching.Normalize("မိုး") != LyricsMatching.Normalize("မို"), "Myanmar vowel/combining marks were stripped.");
        return Task.CompletedTask;
    }

    public static async Task ProviderAsync()
    {
        var handler = new Handler((request, token) =>
        {
            Check(request.Headers.UserAgent.ToString().Contains("NarHtaungLite"), "Requests did not identify the application.");
            Check(Uri.UnescapeDataString(request.RequestUri!.Query).Contains("track_name=မိုး"), "Burmese query was not encoded correctly.");
            return Task.FromResult(Json(new[] { Record(10, "မိုး", "Artist", 200) }));
        });
        var client = new LrclibClient(new HttpClient(handler), "NarHtaungLite/1.2 (https://example.com)");
        var records = await client.SearchAsync("မိုး", "Artist", default);
        Check(records.Count == 1 && records[0].SyncedLyrics is not null, "The public API record was not decoded.");
        var busyHandler = new Handler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("<html>Too many requests</html>") };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return Task.FromResult(response);
        });
        var busy = new LrclibClient(new HttpClient(busyHandler), "Fixture/1.0");
        await Throws<LyricsProviderException>(() => busy.SearchAsync("one", default));
        await Throws<LyricsProviderException>(() => busy.SearchAsync("two", default));
        Check(busyHandler.Calls == 1, "Retry-After was ignored or a non-JSON error body was parsed.");
        var malformed = new LrclibClient(new HttpClient(new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not json", Encoding.UTF8, "application/json") }))), "Fixture/1.0");
        await Throws<LyricsProviderException>(() => malformed.SearchAsync("song", default));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Throws<OperationCanceledException>(() => client.SearchAsync("မိုး", "Artist", cancelled.Token));
    }

    public static async Task NativeCancellationAsync()
    {
        // Reproduce the phone's AndroidMessageHandler "Canceled" error: the transport
        // fails with a non-OCE after its token is canceled. It must never reach a renderer.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var handler = new Handler(async (_, token) =>
        {
            if (++calls > 1) return Json(new[] { Record(11, "Song", "Artist", 200) });
            started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
            catch (OperationCanceledException) { throw new NativeTransportException("Canceled"); }
            throw new Exception("Unreachable");
        });
        var timeout = new LrclibClient(new HttpClient(handler), "Fixture/1.0", TimeSpan.FromMilliseconds(80));
        await Throws<LyricsProviderException>(() => timeout.SearchAsync("song", default));
        Check((await timeout.SearchAsync("song", default)).Count == 1, "A timed-out native request blocked subsequent searches.");

        started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); calls = 0;
        var client = new LrclibClient(new HttpClient(handler), "Fixture/1.0");
        using var stop = new CancellationTokenSource();
        var pending = client.SearchAsync("song", stop.Token);
        await started.Task; stop.Cancel();
        try { await pending; throw new Exception("Canceled navigation returned lyrics."); }
        catch (OperationCanceledException ex) { Check(ex.CancellationToken == stop.Token, "Caller cancellation lost its original token."); }
        Check((await client.SearchAsync("song", default)).Count == 1, "Canceled navigation prevented later searches.");

        var brokenStream = new LrclibClient(new HttpClient(new Handler((_, _) => throw new IOException("Connection reset"))), "Fixture/1.0");
        await Throws<LyricsProviderException>(() => brokenStream.SearchAsync("song", default));
    }

    public static async Task PersistenceAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "NHL-LyricsTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var song = new Song { Title = "Ma Shi Ma Phit (Official Music Video)", Author = "Uploader", VideoId = "video-1", FilePath = "/old/location.m4a" };
            var cache = new LyricsCache(root);
            var chosen = new SavedLyrics { Record = Record(20, "မရှိမဖြစ်", "Artist", 200), DelaySeconds = 6.5, UserSelected = true };
            await cache.SaveAsync(song, chosen, default);
            var relocated = new Song { VideoId = song.VideoId, FilePath = "/new/location.m4a" };
            var handler = new Handler((_, _) => throw new Exception("An offline saved match contacted LRCLIB."));
            var service = new LyricsService(new LrclibClient(new HttpClient(handler), "Fixture/1.0"), new LyricsCache(root));
            var restored = await service.FindAsync(relocated, 200, default);
            Check(restored.Match?.Record.Id == 20 && restored.Match.DelaySeconds == 6.5 && handler.Calls == 0, "Match/offset did not survive restart or relocation.");
            var alias = await cache.ReadAliasAsync(song, default);
            Check(alias?.Title == "မရှိမဖြစ်" && alias.Artist == "Artist", "A confirmed spelling alias was not saved.");
            // Same title/channel in a new video may use the confirmed spelling, but must pass duration again.
            var other = new Song { Title = song.Title, Author = song.Author, VideoId = "video-2" };
            var aliases = new Handler((request, _) =>
            {
                Check(Uri.UnescapeDataString(request.RequestUri!.Query).Contains("မရှိမဖြစ်"), "Saved spelling was not used for lookup.");
                return Task.FromResult(Json(new[] { chosen.Record }));
            });
            var aliasService = new LyricsService(new LrclibClient(new HttpClient(aliases), "Fixture/1.0"), new LyricsCache(root));
            Check((await aliasService.FindAsync(other, 200, default)).Match?.Record.Id == 20, "A confirmed alias could not identify another recording.");
            Check((await cache.ReadAsync(other, default))?.DelaySeconds == 0, "An intro offset leaked into another video.");
            Check(!Directory.EnumerateFiles(Path.Combine(root, "lyrics"), "*.tmp").Any(), "Temporary cache writes leaked.");
        }
        finally { Directory.Delete(root, true); }
    }

    public static async Task ResolutionAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "NHL-LyricsTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var song = new Song { Title = "Ma Shi Ma Phit (Official Music Video)", Author = "Uploader", VideoId = "video-3" };
            var handler = new Handler((_, _) => Task.FromResult(Json(new[] { Record(30, "Ma Shi Ma Phit", "Artist", 200) })));
            var creditsCalls = 0;
            var service = new LyricsService(new LrclibClient(new HttpClient(handler), "Fixture/1.0"), new LyricsCache(root), (_, _) =>
            {
                creditsCalls++;
                return Task.FromResult(new LyricsSource(song.Title, song.Author, "Ma Shi Ma Phit · Artist"));
            });
            Check((await service.FindAsync(song, 200, default)).Match?.Record.Id == 30 && creditsCalls == 1, "Description metadata was not used after uncertain title matching.");
            var ambiguous = new Song { Title = "Ma Shi Ma Phit (Official Music Video)", Author = "Unknown artist", VideoId = "video-4" };
            var noCredits = new LyricsService(new LrclibClient(new HttpClient(handler), "Fixture/1.0"), new LyricsCache(root));
            var unresolved = await noCredits.FindAsync(ambiguous, 200, default);
            Check(unresolved.Match is null && unresolved.Candidates.Count == 1, "An uncertain result was silently saved.");
            var requests = handler.Calls;
            await noCredits.FindAsync(ambiguous, 200, default);
            Check(handler.Calls == requests, "Reopening an unresolved song repeatedly hits the provider.");
            var manual = new SavedLyrics { Record = unresolved.Candidates[0].Record, UserSelected = true };
            await noCredits.SaveAsync(ambiguous, manual, default);
            Check((await noCredits.FindAsync(ambiguous, 200, default)).Match?.UserSelected == true, "A manual choice was overwritten by a cached miss.");
        }
        finally { Directory.Delete(root, true); }
    }

    private static LyricsRecord Record(long id, string title, string artist, double duration) => new()
    { Id = id, TrackName = title, ArtistName = artist, AlbumName = "Fixture", Duration = duration, PlainLyrics = "Original fixture words", SyncedLyrics = "[00:02.00] Original fixture words\n[00:05.50] More fixture words" };
    private static HttpResponseMessage Json(IEnumerable<LyricsRecord> records) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(records.ToList(), LyricsJsonContext.Default.ListLyricsRecord), Encoding.UTF8, "application/json") };
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Throws<T>(Func<Task> action) where T : Exception
    { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { Calls++; return send(request, token); }
    }
    private sealed class NativeTransportException(string message) : Exception(message);
}
