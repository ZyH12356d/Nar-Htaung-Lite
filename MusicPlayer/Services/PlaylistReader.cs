using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using YoutubeExplode;
using YoutubeExplode.Channels;
using YoutubeExplode.Common;
using YoutubeExplode.Exceptions;
using YoutubeExplode.Playlists;
using YoutubeExplode.Videos;

namespace MusicPlayer.Services;

internal sealed record PlaylistReadResult(Playlist Playlist, List<PlaylistVideo> Videos, bool IsMix, int SkippedCount);

internal static class PlaylistReader
{
    // Radio mixes keep generating recommendations; import a finite snapshot instead of chasing them indefinitely.
    internal const int MixTrackLimit = 50;

    public static async Task<PlaylistReadResult> ReadAsync(YoutubeClient youtube, HttpClient http,
        PlaylistId id, CancellationToken cancellationToken, int maxTracks = int.MaxValue)
    {
        var playlist = await youtube.Playlists.GetAsync(id, cancellationToken);
        var isMix = playlist.Count is null && id.Value.StartsWith("RD", StringComparison.Ordinal);
        var limit = isMix ? Math.Min(MixTrackLimit, maxTracks) : maxTracks;
        try
        {
            var videos = new List<PlaylistVideo>();
            var seen = new HashSet<string>();
            await foreach (var video in youtube.Playlists.GetVideosAsync(id, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seen.Add(video.Id.Value)) videos.Add(video);
                if (videos.Count >= limit) break;
            }
            return new(playlist, videos, isMix, 0);
        }
        catch (YoutubeExplodeException ex) when (ex.Message.StartsWith("Failed to extract the video ", StringComparison.Ordinal))
        {
            // YoutubeExplode rejects a whole batch when even one entry has no author/channel metadata.
            // Read those public metadata pages tolerantly; artist information is optional for downloading audio.
            return await ReadMetadataAsync(http, playlist, isMix, limit, cancellationToken);
        }
    }

    private static async Task<PlaylistReadResult> ReadMetadataAsync(HttpClient http, Playlist playlist,
        bool isMix, int limit, CancellationToken cancellationToken)
    {
        var videos = new List<PlaylistVideo>();
        var seen = new HashSet<string>();
        string? lastVideoId = null, visitorData = null;
        var lastIndex = 0;
        var skipped = 0;
        while (videos.Count < limit)
        {
            using var request = CreateNextRequest(playlist.Id, lastVideoId, lastIndex, visitorData);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            var panel = At(root, "contents", "twoColumnWatchNextResults", "playlist", "playlist");
            if (panel.ValueKind != JsonValueKind.Object)
                throw new PlaylistUnavailableException("YouTube did not return an accessible playlist.");
            var entries = At(panel, "contents");
            if (entries.ValueKind != JsonValueKind.Array)
                throw new YoutubeExplodeException("YouTube returned a playlist format the app couldn’t read.");
            visitorData ??= String(At(root, "responseContext", "visitorData"));
            var discovered = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var video = At(entry, "playlistPanelVideoRenderer");
                if (video.ValueKind != JsonValueKind.Object) continue;
                var index = At(video, "navigationEndpoint", "watchEndpoint", "index");
                if (index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var value)) lastIndex = value;
                if (VideoId.TryParse(String(At(video, "videoId"))) is not { } videoId) continue;
                // Advance across unavailable entries too, so a page of hidden videos cannot truncate the playlist.
                lastVideoId = videoId.Value;
                if (!seen.Add(videoId.Value)) continue;
                discovered++;
                if (At(video, "isPlayable").ValueKind == JsonValueKind.False ||
                    At(video, "unplayableText").ValueKind is JsonValueKind.Object or JsonValueKind.String)
                {
                    skipped++;
                    continue;
                }
                videos.Add(ParseVideo(playlist.Id, videoId, video));
                if (videos.Count >= limit) break;
            }
            if (discovered == 0) break;
        }
        return new(playlist, videos, isMix, skipped);
    }

    private static HttpRequestMessage CreateNextRequest(PlaylistId id, string? videoId, int index, string? visitorData)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("playlistId", id.Value);
            json.WriteString("videoId", videoId);
            json.WriteNumber("playlistIndex", index);
            json.WriteStartObject("context");
            json.WriteStartObject("client");
            json.WriteString("clientName", "WEB");
            // Match the public playlist endpoint used by the installed YoutubeExplode version.
            json.WriteString("clientVersion", "2.20210408.08.00");
            json.WriteString("hl", "en");
            json.WriteString("gl", "US");
            json.WriteNumber("utcOffsetMinutes", 0);
            json.WriteString("visitorData", visitorData);
            json.WriteEndObject();
            json.WriteEndObject();
            json.WriteEndObject();
        }
        var request = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/next?hl=en")
        {
            Content = new ByteArrayContent(buffer.ToArray())
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0");
        request.Headers.Add("Origin", "https://www.youtube.com");
        return request;
    }

    private static PlaylistVideo ParseVideo(PlaylistId playlistId, VideoId id, JsonElement video)
    {
        var byline = At(video, "longBylineText");
        if (string.IsNullOrWhiteSpace(Text(byline))) byline = At(video, "shortBylineText");
        var authorName = Text(byline);
        // A default channel ID means unknown. Never invent a real channel identity for missing metadata.
        var author = new Author(FindChannelId(byline) ?? default,
            string.IsNullOrWhiteSpace(authorName) ? "Unknown artist" : authorName);
        var title = Text(At(video, "title"));
        var thumbnails = new List<Thumbnail>();
        var images = At(video, "thumbnail", "thumbnails");
        if (images.ValueKind == JsonValueKind.Array)
            foreach (var image in images.EnumerateArray())
            {
                var url = String(At(image, "url"));
                var width = At(image, "width");
                var height = At(image, "height");
                if (url is not null && width.ValueKind == JsonValueKind.Number && height.ValueKind == JsonValueKind.Number &&
                    width.TryGetInt32(out var w) && height.TryGetInt32(out var h) && w > 0 && h > 0)
                    thumbnails.Add(new Thumbnail(url, new Resolution(w, h)));
            }
        if (thumbnails.Count == 0)
            thumbnails.Add(new Thumbnail($"https://i.ytimg.com/vi/{id.Value}/hqdefault.jpg", new Resolution(480, 360)));
        TimeSpan? duration = null;
        if (double.TryParse(String(At(video, "lengthSeconds")), CultureInfo.InvariantCulture, out var seconds) &&
            double.IsFinite(seconds) && seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
            duration = TimeSpan.FromSeconds(seconds);
        else if (TimeSpan.TryParseExact(Text(At(video, "lengthText")),
            new[] { @"m\:ss", @"mm\:ss", @"h\:mm\:ss", @"hh\:mm\:ss" }, CultureInfo.InvariantCulture, out var parsed)) duration = parsed;
        return new PlaylistVideo(playlistId, id, string.IsNullOrWhiteSpace(title) ? "Untitled track" : title, author, duration, thumbnails);
    }

    private static ChannelId? FindChannelId(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
            foreach (var property in node.EnumerateObject())
            {
                if (property.Name == "browseId" && ChannelId.TryParse(String(property.Value)) is { } id) return id;
                if (FindChannelId(property.Value) is { } nested) return nested;
            }
        if (node.ValueKind == JsonValueKind.Array)
            foreach (var item in node.EnumerateArray())
                if (FindChannelId(item) is { } id) return id;
        return null;
    }

    private static JsonElement At(JsonElement node, params string[] path)
    {
        foreach (var key in path)
            if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(key, out node)) return default;
        return node;
    }
    private static string? String(JsonElement node) => node.ValueKind == JsonValueKind.String ? node.GetString() : null;
    private static string Text(JsonElement node)
    {
        if (String(At(node, "simpleText")) is { } text) return text;
        var runs = At(node, "runs");
        return runs.ValueKind == JsonValueKind.Array
            ? string.Concat(runs.EnumerateArray().Select(run => String(At(run, "text")))) : string.Empty;
    }
}
