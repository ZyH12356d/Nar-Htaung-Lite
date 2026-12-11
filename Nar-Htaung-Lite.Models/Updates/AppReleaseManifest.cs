using System.Text.Json;

namespace NarHtaungLite.Models.Updates;

public enum UpdatePlatform { Android, Windows }

public sealed record AppRelease(string DisplayVersion, Version Version, int? VersionCode)
{
    public bool IsNewerThan(Version installed, int? installedCode) =>
        VersionCode is { } publishedCode && installedCode is { } currentCode
            ? publishedCode > currentCode
            : Version > installed;
}

public sealed class AppReleaseManifest
{
    public const string CheckPath = "/api/updates";
    public const string DownloadPage = "https://nar-htaung-website.vercel.app/";
    public static Uri FeedUri { get; } = new(DownloadPage + "release.json");

    private readonly AppRelease? _android;
    private readonly AppRelease? _windows;

    private AppReleaseManifest(AppRelease? android, AppRelease? windows) => (_android, _windows) = (android, windows);

    public AppRelease? ForPlatform(UpdatePlatform platform) => platform == UpdatePlatform.Android ? _android : _windows;

    public static async Task<AppReleaseManifest?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;

        var android = ReadRelease(root, android: true);
        var windows = root.TryGetProperty("windows", out var entry) && entry.ValueKind == JsonValueKind.Object
            ? ReadRelease(entry, android: false)
            : null;
        return android is null && windows is null ? null : new AppReleaseManifest(android, windows);
    }

    public static Version? ParseVersion(string? text) => Version.TryParse(text, out var version)
        ? new Version(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision))
        : null;

    private static AppRelease? ReadRelease(JsonElement release, bool android)
    {
        var displayVersion = ReadString(release, "version");
        if (displayVersion is null || ParseVersion(displayVersion) is not { } version ||
            ReadString(release, "downloadUrl") is not { } url || string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(FeedUri, url, out var installer) || installer.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(installer.UserInfo)) return null;
        if (android && !installer.AbsolutePath.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)) return null;

        int? versionCode = android && release.TryGetProperty("versionCode", out var code) &&
            code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var publishedCode) && publishedCode > 0
                ? publishedCode : null;
        return new AppRelease(displayVersion, version, versionCode);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
