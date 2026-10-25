using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed class LyricsCache(string root)
{
    private readonly string _directory = Path.Combine(root, "lyrics");
    private readonly SemaphoreSlim _writes = new(1, 1);
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string SongKey(Song song) => !string.IsNullOrWhiteSpace(song.VideoId) ? "youtube:" + song.VideoId : "local:" + song.Id;
    private string MatchPath(Song song) => Path.Combine(_directory, Hash(SongKey(song)) + ".json");
    private string AliasPath(Song song) => Path.Combine(_directory, "alias-" + Hash(LyricsMatching.Normalize(LyricsMatching.CleanTitle(song.Title)) + ":" + LyricsMatching.Normalize(LyricsMatching.CleanArtist(song.Author))) + ".json");

    public Task<SavedLyrics?> ReadAsync(Song song, CancellationToken token) => ReadAsync(MatchPath(song), LyricsJsonContext.Default.SavedLyrics, token);
    public Task<LyricsIdentity?> ReadAliasAsync(Song song, CancellationToken token) => ReadAsync(AliasPath(song), LyricsJsonContext.Default.LyricsIdentity, token);

    private static async Task<T?> ReadAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken token)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length > 2 * 1024 * 1024) return default;
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, true);
            return await JsonSerializer.DeserializeAsync(file, type, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }

    public async Task SaveAsync(Song song, SavedLyrics lyrics, CancellationToken token)
    {
        await _writes.WaitAsync(token);
        try
        {
            await WriteAsync(MatchPath(song), lyrics, LyricsJsonContext.Default.SavedLyrics, token).ConfigureAwait(false);
            if (lyrics.UserSelected)
            {
                // A confirmed romanized/Burmese spelling pair can help another video with the same title/channel.
                try { await WriteAsync(AliasPath(song), new LyricsIdentity(lyrics.Record.TrackName, lyrics.Record.ArtistName), LyricsJsonContext.Default.LyricsIdentity, token).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { System.Diagnostics.Debug.WriteLine(ex.Message); }
            }
        }
        finally { _writes.Release(); }
    }

    private async Task WriteAsync<T>(string path, T value, JsonTypeInfo<T> type, CancellationToken token)
    {
        Directory.CreateDirectory(_directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
                await JsonSerializer.SerializeAsync(file, value, type, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
