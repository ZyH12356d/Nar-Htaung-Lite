using System.Net;
using System.Text.Json;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed class LyricsProviderException(string message) : Exception(message);

// Shared by every lyrics view: sequential requests, bounded reads, and a shared Retry-After window.
public sealed class LrclibClient(HttpClient http, string userAgent, TimeSpan? requestTimeout = null)
{
    private readonly SemaphoreSlim _requests = new(1, 1);
    private DateTimeOffset _nextRequest, _retryAfter;

    public Task<IReadOnlyList<LyricsRecord>> SearchAsync(string title, string? artist, CancellationToken token) =>
        SearchQueryAsync("track_name=" + Uri.EscapeDataString(title.Trim()) + (string.IsNullOrWhiteSpace(artist) ? "" : "&artist_name=" + Uri.EscapeDataString(artist.Trim())), token);

    public Task<IReadOnlyList<LyricsRecord>> SearchAsync(string query, CancellationToken token) =>
        string.IsNullOrWhiteSpace(query) ? Task.FromResult<IReadOnlyList<LyricsRecord>>(Array.Empty<LyricsRecord>())
            : SearchQueryAsync("q=" + Uri.EscapeDataString(query.Trim()), token);

    private async Task<IReadOnlyList<LyricsRecord>> SearchQueryAsync(string query, CancellationToken token)
    {
        await _requests.WaitAsync(token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (_retryAfter > now) throw new LyricsProviderException($"LRCLIB is busy. Try again in {Math.Ceiling((_retryAfter - now).TotalSeconds):0} seconds.");
            if (_nextRequest > now) await Task.Delay(_nextRequest - now, token);
            timeout.CancelAfter(requestTimeout ?? TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://lrclib.net/api/search?" + query);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable)
            {
                _retryAfter = response.Headers.RetryAfter?.Date ?? DateTimeOffset.UtcNow + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30));
                if (_retryAfter <= DateTimeOffset.UtcNow) _retryAfter = DateTimeOffset.UtcNow.AddSeconds(1);
                throw new LyricsProviderException("LRCLIB is busy. Please try again shortly.");
            }
            if (response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<LyricsRecord>();
            if (!response.IsSuccessStatusCode) throw new LyricsProviderException("Lyrics could not be loaded from LRCLIB. Please try again.");
            if (response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/problem+json"))
                throw new LyricsProviderException("LRCLIB returned an unexpected response. Please try again.");
            const int maximumBytes = 2 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > maximumBytes) throw new LyricsProviderException("The lyrics response was too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + count > maximumBytes) throw new LyricsProviderException("The lyrics response was too large.");
                buffer.Write(chunk, 0, count);
            }
            buffer.Position = 0;
            return await JsonSerializer.DeserializeAsync(buffer, LyricsJsonContext.Default.ListLyricsRecord, timeout.Token).ConfigureAwait(false) ?? new List<LyricsRecord>();
        }
        // Android's native handler can surface a transport exception with message
        // "Canceled", rather than OperationCanceledException. Map the token state
        // before classifying the exception so ordinary navigation/timeouts stay local.
        catch (Exception ex) when (token.IsCancellationRequested)
        { throw new OperationCanceledException("Lyrics lookup was canceled.", ex, token); }
        catch (Exception) when (timeout.IsCancellationRequested)
        { throw new LyricsProviderException("Lyrics took too long to load. Check your connection and try again."); }
        catch (OperationCanceledException)
        { throw new LyricsProviderException("Lyrics took too long to load. Check your connection and try again."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex.GetType().Namespace is "Java.IO" or "Java.Net" or "Javax.Net.Ssl")
        { throw new LyricsProviderException("Connect to the internet to find lyrics. Saved lyrics work offline."); }
        catch (JsonException) { throw new LyricsProviderException("LRCLIB returned an unreadable response. Please try again."); }
        finally { _nextRequest = DateTimeOffset.UtcNow.AddMilliseconds(300); _requests.Release(); }
    }
}
