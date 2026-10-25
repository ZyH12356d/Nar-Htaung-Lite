using System.Security.Cryptography;
using System.Text;

namespace MusicPlayer.Services;

internal static class AudioFilePaths
{
    // Titles belong in the library and audio tags. Multibyte titles can exceed a file system's
    // byte limit even when their character count looks short enough.
    public static string CreateDownloadPath(string root, string videoId) =>
        Path.Combine(root, $"audio-{videoId}-{Guid.NewGuid():N}.m4a");

    public static string CreateDeletionPath(string originalPath) => Path.Combine(
        Path.GetDirectoryName(originalPath)!, DeletionPrefix(originalPath) + Guid.NewGuid().ToString("N"));

    public static string? FindStagedDeletion(string originalPath)
    {
        var directory = Path.GetDirectoryName(originalPath);
        if (directory is null || !Directory.Exists(directory)) return null;
        var prefix = DeletionPrefix(originalPath);
        var legacyPrefix = Path.GetFileName(originalPath) + ".delete-";
        // Enumerate the directory rather than passing the long legacy name as an OS search pattern.
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var name = Path.GetFileName(path);
            if (Matches(name, prefix) || Matches(name, legacyPrefix)) return path;
        }
        return null;
    }

    private static bool Matches(string name, string prefix) => name.StartsWith(prefix, StringComparison.Ordinal) &&
        Guid.TryParseExact(name[prefix.Length..], "N", out _);

    // Hash only the basename so interrupted deletions can also be recovered after a backup restore
    // relocates the app-data directory. The GUID keeps staging operations independent.
    private static string DeletionPrefix(string originalPath) => ".delete-" +
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFileName(originalPath)))) + "-";
}
