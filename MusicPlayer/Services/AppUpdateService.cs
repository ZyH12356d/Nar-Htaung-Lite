using System.Globalization;
using System.Text.Json;
using NarHtaungLite.Models.Updates;

namespace MusicPlayer.Services;

internal sealed class AppUpdateService(HttpClient http, UpdatePlatform? platform, string installedVersion,
    int? androidVersionCode = null, Uri? releaseFeed = null, Uri? backend = null)
{
    internal const string DownloadPage = AppReleaseManifest.DownloadPage;
    private int _checked;

    internal async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        if (platform is not { } target || AppReleaseManifest.ParseVersion(installedVersion) is not { } current ||
            Interlocked.Exchange(ref _checked, 1) != 0) return null;

        if (backend is not null)
        {
            var result = await CheckBackendAsync(backend, target, cancellationToken);
            if (result.Checked) return result.Version;
        }

        if (cancellationToken.IsCancellationRequested) return null;
        try
        {
            using var response = await http.GetAsync(releaseFeed ?? AppReleaseManifest.FeedUri, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var manifest = await AppReleaseManifest.ReadAsync(stream, cancellationToken);
            var release = manifest?.ForPlatform(target);
            return release?.IsNewerThan(current, androidVersionCode) == true ? release.DisplayVersion : null;
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            return null;
        }
    }

    private async Task<(bool Checked, string? Version)> CheckBackendAsync(Uri baseUri, UpdatePlatform target,
        CancellationToken cancellationToken)
    {
        var platformName = target == UpdatePlatform.Android ? "android" : "windows";
        var path = $"{AppReleaseManifest.CheckPath}?platform={platformName}&version={Uri.EscapeDataString(installedVersion)}";
        if (target == UpdatePlatform.Android && androidVersionCode is > 0)
            path += "&versionCode=" + androidVersionCode.Value.ToString(CultureInfo.InvariantCulture);

        try
        {
            using var response = await http.GetAsync(new Uri(baseUri, path), cancellationToken);
            if (!response.IsSuccessStatusCode) return default;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var result = document.RootElement;
            if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("updateAvailable", out var available)) return default;
            if (available.ValueKind == JsonValueKind.False) return (true, null);
            if (available.ValueKind != JsonValueKind.True || !result.TryGetProperty("latestVersion", out var latest) ||
                latest.ValueKind != JsonValueKind.String) return default;

            var version = latest.GetString();
            return AppReleaseManifest.ParseVersion(version) is null ? default : (true, version);
        }
        catch (Exception ex) when (IsUnavailable(ex))
        {
            return default;
        }
    }

    private static bool IsUnavailable(Exception ex) =>
        ex is HttpRequestException or IOException or JsonException or OperationCanceledException;
}
