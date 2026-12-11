using NarHtaungLite.Models.Updates;

namespace NarHtaungLite.Backend.Endpoints.Updates;

internal static class AppUpdateEndpoint
{
    internal static void MapAppUpdateEndpoint(this WebApplication app) =>
        app.MapGet(AppReleaseManifest.CheckPath, CheckAsync).AllowAnonymous();

    private static async Task<IResult> CheckAsync(string? platform, string? version, int? versionCode,
        AppReleaseFeed feed, CancellationToken cancellationToken)
    {
        var target = platform?.ToLowerInvariant() switch
        {
            "android" => (UpdatePlatform?)UpdatePlatform.Android,
            "windows" => UpdatePlatform.Windows,
            _ => null
        };
        if (target is null || AppReleaseManifest.ParseVersion(version) is not { } installed || versionCode is <= 0)
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest,
                title: "Provide an Android or Windows platform, a numeric version, and an optional positive Android version code.");

        var manifest = await feed.GetAsync(cancellationToken);
        if (manifest is null)
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Release information is unavailable.");

        var release = manifest.ForPlatform(target.Value);
        return Results.Ok(new
        {
            updateAvailable = release?.IsNewerThan(installed, versionCode) == true,
            latestVersion = release?.DisplayVersion,
            downloadUrl = AppReleaseManifest.DownloadPage
        });
    }
}
