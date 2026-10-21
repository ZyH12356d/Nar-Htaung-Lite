using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace MusicPlayer.Services;

// YoutubeExplode validates every returned format before AudioDownloadPolicy can select one.
// Unused video/WebM formats must not make an M4A download fail their CDN access checks.
internal sealed class YoutubeAudioHttpHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var uri = request.RequestUri!;
        var isYoutube = uri.Host.Equals("youtube.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".youtube.com", StringComparison.OrdinalIgnoreCase);
        var isMedia = uri.Host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);
        if (response.StatusCode == HttpStatusCode.Forbidden && (isYoutube || isMedia))
        {
            response.Dispose();
            // Keep the failing phase, without exposing signed URLs, cookies, or tokens.
            // A denied request is permanent for this attempt; do not let the library repeat it six times.
            throw new YoutubeAccessDeniedException(isMedia ? "audio stream" :
                uri.AbsolutePath.EndsWith("/player", StringComparison.Ordinal) ? "player request" : "metadata request");
        }

        if (!response.IsSuccessStatusCode || !isYoutube || uri.AbsolutePath != "/youtubei/v1/player")
            return response;

        try
        {
            var content = await response.Content.ReadAsStringAsync(cancellationToken);
            // Leave unavailable/private/age-restricted playability information untouched.
            if (JsonNode.Parse(content)?["streamingData"] is not JsonObject data)
                return response;
            foreach (var field in new[] { "formats", "adaptiveFormats" })
            {
                if (data[field] is not JsonArray formats) continue;
                for (var i = formats.Count - 1; i >= 0; i--)
                {
                    var mime = formats[i]?["mimeType"]?.GetValue<string>();
                    if (mime?.Split(';', 2)[0].Trim().Equals("audio/mp4", StringComparison.OrdinalIgnoreCase) != true)
                        formats.RemoveAt(i);
                }
            }
            // Keep every original M4A bitrate so the existing quality policy still chooses the best.
            var root = data.Root;
            var replacement = new StringContent(root.ToJsonString(), Encoding.UTF8, "application/json");
            response.Content.Dispose();
            response.Content = replacement;
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}

internal sealed class YoutubeAccessDeniedException(string requestKind) : Exception(
    $"YouTube denied the {requestKind} (HTTP 403). Retry the track; if it keeps failing, try another connection.");
