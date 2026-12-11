using System.Net;
using MusicPlayer.Services;
using NarHtaungLite.Models.Updates;

internal static class AppUpdateRegression
{
    public static async Task VersionsAsync()
    {
        const string android = """{"version":"1.10","downloadUrl":"https://example.com/music.apk"}""";
        Check(await ReadAsync(android, UpdatePlatform.Android, "1.9") == "1.10", "Versions were compared alphabetically.");
        Check(await ReadAsync(android, UpdatePlatform.Android, "1.10.0") is null, "An equivalent version prompted an update.");
        Check(await ReadAsync(android, UpdatePlatform.Android, "1.11") is null, "An older release prompted a downgrade.");
        Check(await ReadAsync(android, UpdatePlatform.Windows, "1.0.0.1") is null, "Windows offered an Android release.");

        const string manifest = """
            {"version":"1.3","versionCode":9,"downloadUrl":"/downloads/music.apk",
             "windows":{"version":"2.0.0.3","downloadUrl":"https://example.com/music-windows.zip"}}
            """;
        Check(await ReadAsync(manifest, UpdatePlatform.Android, "1.3", 8) == "1.3", "The newer Android build was missed.");
        Check(await ReadAsync(manifest, UpdatePlatform.Android, "1.3", 9) is null, "The installed Android build prompted an update.");
        Check(await ReadAsync(manifest, UpdatePlatform.Windows, "2.0.0.2") == "2.0.0.3", "The newer Windows build was missed.");
        Check(await ReadAsync(manifest, UpdatePlatform.Windows, "2.0.0.3") is null, "The installed Windows build prompted an update.");
    }

    public static async Task UnavailableAsync()
    {
        Check(await ReadAsync("<html></html>", UpdatePlatform.Android, "1.3") is null, "An invalid feed prompted an update.");
        Check(await ReadAsync("""{"version":"1.5"}""", UpdatePlatform.Android, "1.3") is null, "A release without an installer prompted an update.");
        using var http = new HttpClient(new ManifestHandler(() => throw new HttpRequestException("Offline")));
        Check(await new AppUpdateService(http, UpdatePlatform.Android, "1.3").CheckAsync(default) is null,
            "A connection error escaped the update check.");

        using var handler = new ManifestHandler(() => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var missing = new HttpClient(handler);
        var updates = new AppUpdateService(missing, UpdatePlatform.Android, "1.3");
        Check(await updates.CheckAsync(default) is null && await updates.CheckAsync(default) is null && handler.Requests == 1,
            "An unavailable feed interrupted startup or was repeatedly requested.");
    }

    public static async Task BackendAsync()
    {
        var backend = new Uri("https://backend.example.invalid");
        const string update = """{"updateAvailable":true,"latestVersion":"1.3"}""";
        const string current = """{"updateAvailable":false,"latestVersion":null}""";
        const string manifest = """{"version":"1.4","downloadUrl":"/downloads/music.apk"}""";
        const string android = "/api/updates?platform=android&version=1.3&versionCode=4";
        const string windows = "/api/updates?platform=windows&version=1.3.0.4";

        using var androidHandler = new UpdateHandler(backend, android, update);
        using var androidHttp = new HttpClient(androidHandler);
        var updates = new AppUpdateService(androidHttp, UpdatePlatform.Android, "1.3", 4, backend: backend);
        Check(await updates.CheckAsync(default) == "1.3", "The app missed an Android build update from the backend.");
        Check(await updates.CheckAsync(default) is null && androidHandler.Requests == 1, "The backend was checked twice.");

        using var windowsHandler = new UpdateHandler(backend, windows, current);
        using var windowsHttp = new HttpClient(windowsHandler);
        Check(await new AppUpdateService(windowsHttp, UpdatePlatform.Windows, "1.3.0.4", backend: backend).CheckAsync(default) is null &&
            windowsHandler.Requests == 1, "The app ignored an up-to-date backend response.");

        using var fallbackHandler = new UpdateHandler(backend, android, null, manifest);
        using var fallbackHttp = new HttpClient(fallbackHandler);
        Check(await new AppUpdateService(fallbackHttp, UpdatePlatform.Android, "1.3", 4, backend: backend).CheckAsync(default) == "1.4" &&
            fallbackHandler.Requests == 2, "An older backend prevented the app from using the public release manifest.");
    }

    private static async Task<string?> ReadAsync(string json, UpdatePlatform platform, string installed, int? androidVersionCode = null)
    {
        using var http = new HttpClient(new ManifestHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json)
        }));
        return await new AppUpdateService(http, platform, installed, androidVersionCode).CheckAsync(default);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private sealed class ManifestHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri == AppUpdateService.DownloadPage + "release.json",
                "The app checked an unexpected release endpoint.");
            return Task.FromResult(response());
        }
    }

    private sealed class UpdateHandler(Uri backend, string path, string? backendJson, string? fallbackJson = null) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Check(request.Method == HttpMethod.Get && request.Headers.Authorization is null, "The app used a signed-in update request.");
            if (Requests == 1)
            {
                Check(request.RequestUri == new Uri(backend, path), "The app sent the wrong installed version to the backend.");
                return Task.FromResult(backendJson is null ? new HttpResponseMessage(HttpStatusCode.NotFound) : Json(backendJson));
            }

            Check(request.RequestUri == AppReleaseManifest.FeedUri && fallbackJson is not null, "The app made an unexpected fallback request.");
            return Task.FromResult(Json(fallbackJson!));
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    }
}
