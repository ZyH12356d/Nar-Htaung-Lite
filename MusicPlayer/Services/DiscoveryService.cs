using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YoutubeExplode.Common;
using YoutubeExplode.Playlists;
using YoutubeExplode.Search;
using YoutubeExplode.Videos;

namespace MusicPlayer.Services;

internal sealed record DiscoveryTrack(string Id, string Title, string Artist, string? ChannelId,
    string? Artwork, TimeSpan? Duration)
{
    public static DiscoveryTrack FromVideo(PlaylistVideo video) => new(video.Id.Value, video.Title,
        video.Author.ChannelTitle, video.Author.ChannelId.Value,
        video.Thumbnails.OrderByDescending(image => image.Resolution.Width).FirstOrDefault()?.Url,
        video.Duration);

    public IVideo ToVideo() => new VideoSearchResult(Id, Title,
        new Author(YoutubeExplode.Channels.ChannelId.TryParse(ChannelId ?? "") ?? default, Artist),
        Duration, Artwork is null ? [] : [new Thumbnail(Artwork, new Resolution(480, 360))]);
}

internal sealed record DiscoveryEdition(DateTimeOffset FetchedAt, DateOnly? Week, DiscoveryTrack[] Tracks);

[JsonSerializable(typeof(DiscoveryEdition))]
internal partial class DiscoveryJsonContext : JsonSerializerContext;

internal sealed record DiscoveryPlaylists(string? Myanmar, string? Global, string? Weekly, bool RequireWeeklyDate = true)
{
    public static DiscoveryPlaylists PublicTest { get; } = new(
        "PLLKEDbHtfZQ3gnWEqFQWAiO6z-EB6u2ik",
        "PLFgquLnL59alCl_2TQvOiD5Vgm1hCaGSI",
        "PLLKEDbHtfZQ0ro4xiZQnQOU706nKAAIZT",
        RequireWeeklyDate: false);
}

internal sealed record DiscoveryContent(DiscoveryEdition? Weekly, DiscoveryTrack[] ForYou)
{
    public static DiscoveryContent Empty { get; } = new(null, []);
}

internal sealed class DiscoveryService(string cacheDirectory, DiscoveryPlaylists playlists,
    Func<PlaylistId, CancellationToken, Task<PlaylistReadResult>> read,
    Func<bool> isOnline, TimeProvider clock)
{
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private readonly ConcurrentDictionary<string, DiscoveryEdition> _editions = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryAfter = new();
    private readonly string _forYouCachePath = Path.Combine(cacheDirectory, "for-you-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{playlists.Myanmar}|{playlists.Global}|{playlists.Weekly}|{playlists.RequireWeeklyDate}"))) + ".json");
    private DiscoveryEdition? _forYou;
    public const int WeeklyTrackCount = 25;
    public const int ForYouTrackCount = 10;
    public bool IsOnline => isOnline();

    public async Task<DiscoveryContent> LoadAsync(CancellationToken cancellationToken,
        IReadOnlySet<string>? excludedVideoIds = null)
    {
        await _loadLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = clock.GetUtcNow();
            var monday = MyanmarMonday(now);
            var online = IsOnline;
            var weeklySlot = playlists.RequireWeeklyDate ? "weekly-editorial" : "weekly-public";
            if (!online)
            {
                var cachedWeekly = await LoadEditionAsync(weeklySlot, playlists.Weekly, now, monday,
                    cancellationToken, allowNetwork: false).ConfigureAwait(false);
                return new(cachedWeekly, []);
            }

            _forYou ??= await ReadCacheAsync(_forYouCachePath, cancellationToken).ConfigureAwait(false);
            if (_forYou is { } selection && selection.FetchedAt <= now && now - selection.FetchedAt < TimeSpan.FromMinutes(5))
            {
                var cachedWeekly = await LoadEditionAsync(weeklySlot, playlists.Weekly, now, monday,
                    cancellationToken).ConfigureAwait(false);
                return new(cachedWeekly, selection.Tracks);
            }

            // Keep cache keys distinct even when an editor configures the same playlist twice.
            var myanmar = LoadEditionAsync("myanmar", playlists.Myanmar, now, null, cancellationToken);
            var global = LoadEditionAsync("global", playlists.Global, now, null, cancellationToken);
            var weekly = LoadEditionAsync(weeklySlot, playlists.Weekly, now, monday, cancellationToken);
            await Task.WhenAll(myanmar, global, weekly).ConfigureAwait(false);
            var edition = await weekly.ConfigureAwait(false);
            var local = await myanmar.ConfigureAwait(false);
            var international = await global.ConfigureAwait(false);
            var picks = Mix(local?.Tracks ?? [], international?.Tracks ?? [], edition?.Tracks ?? [], excludedVideoIds)
                .Take(ForYouTrackCount).ToArray();
            if (local is not null || international is not null)
            {
                var selected = new DiscoveryEdition(clock.GetUtcNow(), null, picks);
                await SaveCacheAsync(_forYouCachePath, selected, cancellationToken).ConfigureAwait(false);
                _forYou = selected;
            }
            return new(edition, picks);
        }
        finally { _loadLock.Release(); }
    }

    internal static DateOnly MyanmarMonday(DateTimeOffset now)
    {
        var date = DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromMinutes(390)).DateTime);
        var daysSinceMonday = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-daysSinceMonday);
    }

    private static DiscoveryTrack[] Mix(DiscoveryTrack[] myanmar, DiscoveryTrack[] global, DiscoveryTrack[] weekly,
        IReadOnlySet<string>? excludedVideoIds)
    {
        var seen = weekly.Select(track => track.Id).ToHashSet(StringComparer.Ordinal);
        if (excludedVideoIds is not null) seen.UnionWith(excludedVideoIds);
        var local = myanmar.Where(track => seen.Add(track.Id)).ToArray();
        var international = global.Where(track => seen.Add(track.Id)).ToArray();
        Random.Shared.Shuffle(local);
        Random.Shared.Shuffle(international);
        var mixed = new List<DiscoveryTrack>(local.Length + international.Length);
        for (var index = 0; index < Math.Max(local.Length, international.Length); index++)
        {
            if (index < local.Length) mixed.Add(local[index]);
            if (index < international.Length) mixed.Add(international[index]);
        }
        return mixed.ToArray();
    }

    private async Task<DiscoveryEdition?> LoadEditionAsync(string slot, string? configuredId, DateTimeOffset now,
        DateOnly? week, CancellationToken cancellationToken, bool allowNetwork = true)
    {
        if (configuredId is null || PlaylistId.TryParse(configuredId) is not { } id) return null;
        var key = $"{slot}-{id.Value}";
        var path = Path.Combine(cacheDirectory, key + ".json");
        var cached = _editions.GetValueOrDefault(key)
            ?? await ReadCacheAsync(path, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            _editions[key] = cached;
            if (week is { } monday ? cached.Week == monday : now - cached.FetchedAt < TimeSpan.FromDays(1))
                return cached;
        }

        if (!allowNetwork || (_retryAfter.TryGetValue(key, out var retryAt) && retryAt > now)) return cached;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        request.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var playlist = await read(id, request.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var curatedEdition = week is not null && playlists.RequireWeeklyDate;
            var tracks = playlist.Videos
                .Where(video => curatedEdition || video.Duration is null || video.Duration <= TimeSpan.FromMinutes(15))
                .Select(DiscoveryTrack.FromVideo)
                .DistinctBy(track => track.Id).ToArray();
            if (week is { } expectedWeek)
            {
                var marker = "Week of " + expectedWeek.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var publishedWeek = playlist.Playlist.Description?.Split('\n', 2)[0].Trim();
                if (tracks.Length < WeeklyTrackCount ||
                    (playlists.RequireWeeklyDate && (publishedWeek != marker || tracks.Length != WeeklyTrackCount)))
                {
                    _retryAfter[key] = now.AddMinutes(15);
                    return cached;
                }
                tracks = tracks.Take(WeeklyTrackCount).ToArray();
            }

            var edition = new DiscoveryEdition(now, week, tracks);
            await SaveCacheAsync(path, edition, cancellationToken).ConfigureAwait(false);
            _editions[key] = edition;
            return edition;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not load {slot} discovery picks ({ex.GetType().Name}).");
            _retryAfter[key] = now.AddMinutes(15);
            return cached;
        }
    }

    private static async Task<DiscoveryEdition?> ReadCacheAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(path)) return null;
            await using var stream = File.OpenRead(path);
            var saved = await JsonSerializer.DeserializeAsync(stream, DiscoveryJsonContext.Default.DiscoveryEdition,
                cancellationToken).ConfigureAwait(false);
            return saved?.Tracks is not null ? saved : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private async Task SaveCacheAsync(string path, DiscoveryEdition edition, CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(cacheDirectory);
            try
            {
                await using (var stream = File.Create(temporary))
                    await JsonSerializer.SerializeAsync(stream, edition, DiscoveryJsonContext.Default.DiscoveryEdition,
                        cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not cache discovery picks ({ex.GetType().Name}).");
        }
    }
}
