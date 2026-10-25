using System.Net;
using System.Text;
using System.Text.Json;
using MusicPlayer.Models;
using MusicPlayer.Services;

// Original fixture words only. Exercise the real matching/cache/UI without contacting a provider.
internal sealed class PreviewLyricsHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var query = Uri.UnescapeDataString(request.RequestUri!.Query);
        if (query.Contains("boundary-test", StringComparison.OrdinalIgnoreCase))
            return Task.FromException<HttpResponseMessage>(new InvalidOperationException("Simulated unexpected lyrics failure"));
        if (query.Contains("Lyrics performance fixture", StringComparison.OrdinalIgnoreCase))
        {
            var stress = Enumerable.Range(0, 400).Select(i => new LyricLine(i * .5,
                i % 2 == 0 ? $"မိုးရေစက်တွေကြားမှာ · {i + 1}" : $"The city lights are fading · {i + 1}")).ToArray();
            var record = new LyricsRecord { Id = 1000, TrackName = "Lyrics performance fixture", ArtistName = "Fixture Artist", Duration = 243,
                PlainLyrics = string.Join("\n", stress.Select(l => l.Text)),
                SyncedLyrics = string.Join("\n", stress.Select(l => $"[{(int)(l.Seconds / 60):00}:{l.Seconds % 60:00.00}] {l.Text}")) };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(new List<LyricsRecord> { record }, LyricsJsonContext.Default.ListLyricsRecord), Encoding.UTF8, "application/json") });
        }
        if (query.Contains("busy", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var words = new[] { "The city lights are fading", "A quiet road ahead", "I carry home the evening", "And all the words we said", "မိုးရေစက်တွေကြားမှာ", "အိမ်အပြန်လမ်းလေးပေါ်", "The windows catch the sunrise", "The morning finds us here", "We let the silence linger", "And watch the sky turn clear" };
        var synced = string.Join("\n", words.Select((word, i) => $"[{i / 5:00}:{i % 5 * 12:00}.00] {word}"));
        var records = query.Contains("missing", StringComparison.OrdinalIgnoreCase) ? new List<LyricsRecord>() : Fixtures.Songs().Where(s => !string.IsNullOrWhiteSpace(s.Author)).Select((s, i) => new LyricsRecord
        {
            Id = 100 + i, TrackName = s.Title, ArtistName = s.Author, AlbumName = "Evening sessions", Duration = 243,
            PlainLyrics = string.Join("\n", words), SyncedLyrics = query.Contains("plain", StringComparison.OrdinalIgnoreCase) ? null : synced
        }).ToList();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(records, LyricsJsonContext.Default.ListLyricsRecord), Encoding.UTF8, "application/json") });
    }
}
