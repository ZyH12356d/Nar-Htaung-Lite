using System.Text.Json;
using NarHtaungLite.Models.Updates;

namespace NarHtaungLite.Backend.Endpoints.Updates;

internal sealed class AppReleaseFeed(IHttpClientFactory clients, IConfiguration config, ILogger<AppReleaseFeed> logger) : IDisposable
{
    internal const string ClientName = "app-releases";

    private readonly Uri _uri = GetFeedUri(config["AppUpdates:ManifestUrl"]);
    private readonly SemaphoreSlim _refresh = new(1);
    private AppReleaseManifest? _manifest;
    private DateTimeOffset _expiresAt;

    internal async Task<AppReleaseManifest?> GetAsync(CancellationToken cancellationToken)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            if (DateTimeOffset.UtcNow >= _expiresAt)
            {
                _manifest = await FetchAsync(cancellationToken);
                _expiresAt = DateTimeOffset.UtcNow + (_manifest is null ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5));
            }
            return _manifest;
        }
        finally
        {
            _refresh.Release();
        }
    }

    private async Task<AppReleaseManifest?> FetchAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var http = clients.CreateClient(ClientName);
            using var response = await http.GetAsync(_uri, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return await AppReleaseManifest.ReadAsync(stream, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
            ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not check the public app release manifest.");
            return null;
        }
    }

    private static Uri GetFeedUri(string? value)
    {
        if (value is null) return AppReleaseManifest.FeedUri;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && string.IsNullOrEmpty(uri.UserInfo) &&
            (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))) return uri;

        throw new InvalidOperationException("AppUpdates:ManifestUrl must be an HTTPS or loopback HTTP URL.");
    }

    public void Dispose() => _refresh.Dispose();
}
