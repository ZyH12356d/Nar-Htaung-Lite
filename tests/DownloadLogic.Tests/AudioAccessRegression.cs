using System.Net;
using System.Text;
using System.Text.Json;
using MusicPlayer.Services;
using YoutubeExplode;
using YoutubeExplode.Exceptions;

internal static class AudioAccessRegression
{
    private const string VideoId = "jNQXAC9IVRw";

    public static async Task UnusedFormatsAsync()
    {
        // Reproduce the upstream failure: an unused video stream rejects its validation request.
        using (var raw = new AudioHandler())
        using (var http = new HttpClient(raw))
        using (var youtube = new YoutubeClient(http))
        {
            try
            {
                await youtube.Videos.Streams.GetManifestAsync(VideoId);
                throw new Exception("The fixture no longer reproduces an unused format's 403.");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { }
        }

        using var transport = new AudioHandler();
        using var client = new HttpClient(new YoutubeAudioHttpHandler(transport));
        using var audio = new YoutubeClient(client);
        var manifest = await audio.Videos.Streams.GetManifestAsync(VideoId);
        var selected = AudioDownloadPolicy.Select(manifest.GetAudioOnlyStreams());
        Check(selected.Bitrate.BitsPerSecond == 256_000 && selected.Url.Contains("itag=141"),
            "Skipping unused formats reduced the selected original M4A quality.");
        Check(!transport.RequestedItags.Contains("137") && !transport.RequestedItags.Contains("251"),
            "An unused video or WebM format was still validated.");
        await using var stream = await audio.Videos.Streams.GetAsync(selected);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        Check(output.ToArray().SequenceEqual(transport.Bytes), "The selected audio payload changed.");
        stream.Seek(512, SeekOrigin.Begin);
        var resumed = new byte[256];
        var count = await stream.ReadAsync(resumed);
        Check(resumed[..count].SequenceEqual(transport.Bytes.Skip(512).Take(count)),
            "Audio filtering broke byte-range resume.");
    }

    public static async Task RealDenialAsync()
    {
        using var transport = new AudioHandler { DenyAudio = true };
        using var http = new HttpClient(new YoutubeAudioHttpHandler(transport));
        using var youtube = new YoutubeClient(http);
        try
        {
            await DownloadRetryPolicy.ExecuteAsync(async () =>
                await YoutubeAudioHttpHandler.GetAudioManifestAsync(youtube, VideoId, default), (_, _, _) =>
                throw new Exception("Access denial was retried."));
            throw new Exception("A denied audio stream was accepted.");
        }
        catch (YoutubeAccessDeniedException ex)
        {
            Check(ex.Message.Contains("audio stream (HTTP 403)") && !ex.Message.Contains("signature-secret"),
                "The error did not identify the denied phase or exposed a signed URL.");
        }
        Check(transport.PlayerRequests == 1 && transport.RequestedItags.Count == 1,
            "A real denial was repeated automatically or silently switched to another format.");

        using var metadata = new AudioHandler { DenyPlayer = true };
        using var metadataHttp = new HttpClient(new YoutubeAudioHttpHandler(metadata));
        using var metadataYoutube = new YoutubeClient(metadataHttp);
        try
        {
            await YoutubeAudioHttpHandler.GetAudioManifestAsync(metadataYoutube, VideoId, default);
            throw new Exception("A denied player request was accepted.");
        }
        catch (YoutubeAccessDeniedException ex)
        {
            Check(ex.Message.Contains("player request (HTTP 403)"), "A player rejection was mislabeled as an audio rejection.");
        }
        Check(metadata.PlayerRequests == 1, "The same denied player request was sent repeatedly.");
    }

    public static async Task CipherFallbackAsync()
    {
        using var transport = new AudioHandler { CipherFormat = true };
        using var http = new HttpClient(new YoutubeAudioHttpHandler(transport));
        using var youtube = new YoutubeClient(http);
        try
        {
            await youtube.Videos.Streams.GetManifestAsync(VideoId);
            throw new Exception("The fixture did not reproduce the cipher manifest error.");
        }
        catch (YoutubeExplodeException ex) when (ex.Message == "Failed to extract the cipher manifest.") { }

        var manifest = await YoutubeAudioHttpHandler.GetAudioManifestAsync(youtube, VideoId, default);
        var selected = AudioDownloadPolicy.Select(manifest.GetAudioOnlyStreams());
        Check(selected.Bitrate.BitsPerSecond == 256_000 && selected.Url.Contains("itag=141"),
            "The fallback did not keep the highest original bitrate among direct M4A streams.");
        Check(transport.PlayerRequests == 3 && transport.CipherScriptRequests == 2 && !transport.RequestedItags.Contains("142"),
            "The fallback retried an encrypted format or repeated the manifest lookup.");
        await using var source = await youtube.Videos.Streams.GetAsync(selected);
        using var output = new MemoryStream();
        await source.CopyToAsync(output);
        Check(output.ToArray().SequenceEqual(transport.Bytes), "The fallback changed the original audio payload.");

        try
        {
            await youtube.Videos.Streams.GetManifestAsync(VideoId);
            throw new Exception("The fallback leaked direct-only mode into the next lookup.");
        }
        catch (YoutubeExplodeException ex) when (ex.Message == "Failed to extract the cipher manifest.") { }
    }

    public static async Task UnavailableAndCancellationAsync()
    {
        const string privateResponse = """{"playabilityStatus":{"status":"ERROR","reason":"This video is private"}}""";
        using var transport = new AudioHandler { PlayerResponse = privateResponse };
        using var http = new HttpClient(new YoutubeAudioHttpHandler(transport));
        using var result = await http.PostAsync("https://www.youtube.com/youtubei/v1/player", new StringContent("{}"));
        Check(await result.Content.ReadAsStringAsync() == privateResponse,
            "Audio filtering changed the server's unavailable/private response.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await http.PostAsync("https://www.youtube.com/youtubei/v1/player", new StringContent("{}"), cancellation.Token);
            throw new Exception("Cancelled stream preparation continued.");
        }
        catch (OperationCanceledException) { }
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private sealed class AudioHandler : HttpMessageHandler
    {
        public byte[] Bytes { get; } = Enumerable.Range(0, 2048).Select(i => (byte)i).ToArray();
        public List<string> RequestedItags { get; } = new();
        public int PlayerRequests { get; private set; }
        public int CipherScriptRequests { get; private set; }
        public bool DenyAudio { get; init; }
        public bool DenyPlayer { get; init; }
        public bool CipherFormat { get; init; }
        public string? PlayerResponse { get; init; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath == "/sw.js_data")
            {
                var blob = new object?[14];
                blob[13] = "test-visitor";
                return Json(JsonSerializer.Serialize(new object[] { new object?[] { null, null, new object[] { new object[] { blob } } } }));
            }
            if (request.RequestUri.AbsolutePath == "/iframe_api")
                return Json("/s/player/1234abcd/www-widgetapi.js");
            if (request.RequestUri.AbsolutePath.EndsWith("/base.js", StringComparison.Ordinal))
            {
                CipherScriptRequests++;
                return Json("/* Unsupported player script format */");
            }
            if (request.RequestUri.AbsolutePath == "/youtubei/v1/player")
            {
                PlayerRequests++;
                if (DenyPlayer) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
                List<object> audioFormats =
                [
                    Format(251, "audio/webm; codecs=\"opus\"", 256_000),
                    Format(139, "audio/mp4; codecs=\"mp4a.40.2\"", 48_000),
                    Format(141, "audio/mp4; codecs=\"mp4a.40.2\"", 256_000),
                    Format(140, "audio/mp4; codecs=\"mp4a.40.2\"", 128_000)
                ];
                if (CipherFormat) audioFormats.Add(new
                {
                    itag = 142, mimeType = "audio/mp4; codecs=\"mp4a.40.2\"", bitrate = 320_000,
                    contentLength = Bytes.Length.ToString(),
                    signatureCipher = "s=fixture&sp=sig&url=" + Uri.EscapeDataString("https://media.googlevideo.com/videoplayback?itag=142")
                });
                return Json(PlayerResponse ?? JsonSerializer.Serialize(new
                {
                    playabilityStatus = new { status = "OK" },
                    videoDetails = new { videoId = VideoId, title = "Song" },
                    streamingData = new
                    {
                        formats = new[] { Format(137, "video/mp4; codecs=\"avc1.640028\"", 1_000_000) },
                        adaptiveFormats = audioFormats
                    }
                }));
            }
            var query = request.RequestUri.Query.TrimStart('?').Split('&')
                .Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
            var itag = query["itag"];
            RequestedItags.Add(itag);
            if (itag is "137" or "251" || DenyAudio)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var range = query["range"].Split('-').Select(int.Parse).ToArray();
            var bytes = Bytes[range[0]..(Math.Min(range[1] + 1, Bytes.Length))];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
        }
        private object Format(int itag, string mimeType, long bitrate) => new
        {
            itag, mimeType, bitrate, contentLength = Bytes.Length.ToString(),
            url = $"https://media.googlevideo.com/videoplayback?itag={itag}&sig=signature-secret"
        };
        private static Task<HttpResponseMessage> Json(string json) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
}
