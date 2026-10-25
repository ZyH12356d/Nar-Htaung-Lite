using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed class LyricsService(LrclibClient client, LyricsCache cache,
    Func<Song, CancellationToken, Task<LyricsSource>>? sourceDetails = null)
{
    private readonly Dictionary<string, (DateTimeOffset At, LyricsLookup Result)> _recent = new();
    private readonly object _recentLock = new();

    public async Task<LyricsLookup> FindAsync(Song song, double duration, CancellationToken token, bool refresh = false)
    {
        var saved = await cache.ReadAsync(song, token).ConfigureAwait(false);
        if (saved?.Record is { HasLyrics: true }) return new(saved, Array.Empty<LyricsCandidate>());
        var key = LyricsCache.SongKey(song) + ":" + Math.Round(duration);
        lock (_recentLock)
            if (!refresh && _recent.TryGetValue(key, out var recent) && recent.At > DateTimeOffset.UtcNow.AddMinutes(-10)) return recent.Result;

        var identities = LyricsMatching.Identify(song.Title, song.Author).ToList();
        var alias = await cache.ReadAliasAsync(song, token).ConfigureAwait(false);
        if (alias is not null) identities.Insert(0, alias);
        var records = new List<LyricsRecord>();
        var queries = new HashSet<string>();
        async Task Search(LyricsIdentity identity, bool includeArtist)
        {
            var artist = includeArtist ? identity.Artist : "";
            if (queries.Count >= 4 || !queries.Add(identity.Title + "|" + artist)) return;
            records.AddRange(await client.SearchAsync(identity.Title, artist, token).ConfigureAwait(false));
        }
        var first = identities.FirstOrDefault();
        if (first is null) return new(null, Array.Empty<LyricsCandidate>());
        await Search(first, true);
        var ranked = LyricsMatching.Rank(records, identities, duration);
        if (!ranked.Any(c => c.CanAutoMatch))
        {
            await Search(first, false);
            ranked = LyricsMatching.Rank(records, identities, duration);
            // Fetch description credits only on a miss, with a separate short timeout.
            if (!ranked.Any(c => c.CanAutoMatch) && sourceDetails is not null && !string.IsNullOrWhiteSpace(song.VideoId))
            {
                IReadOnlyList<LyricsIdentity> more = Array.Empty<LyricsIdentity>();
                try
                {
                    using var detailsTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    detailsTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                    var source = await sourceDetails(song, detailsTimeout.Token).ConfigureAwait(false);
                    more = LyricsMatching.Identify(source.Title, source.Artist, source.Description);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
                { System.Diagnostics.Debug.WriteLine($"Optional song credits unavailable: {ex.Message}"); }
                identities.AddRange(more);
                ranked = LyricsMatching.Rank(records, identities, duration);
                foreach (var identity in more.Except(LyricsMatching.Identify(song.Title, song.Author)).Take(2))
                {
                    if (ranked.Any(c => c.CanAutoMatch)) break;
                    await Search(identity, true);
                    ranked = LyricsMatching.Rank(records, identities, duration);
                }
            }
            foreach (var identity in identities.Skip(1).Take(2))
            {
                if (ranked.Any(c => c.CanAutoMatch)) break;
                await Search(identity, false);
                ranked = LyricsMatching.Rank(records, identities, duration);
            }
        }
        token.ThrowIfCancellationRequested();
        var automatic = ranked.FirstOrDefault(c => c.CanAutoMatch);
        SavedLyrics? match = automatic is null ? null : new SavedLyrics { Record = automatic.Record };
        if (match is not null) await cache.SaveAsync(song, match, token).ConfigureAwait(false);
        var result = new LyricsLookup(match, ranked.Take(20).ToArray());
        lock (_recentLock)
        {
            if (_recent.Count >= 100) _recent.Clear();
            _recent[key] = (DateTimeOffset.UtcNow, result);
        }
        return result;
    }

    public async Task<IReadOnlyList<LyricsCandidate>> SearchAsync(Song song, double duration, string query, CancellationToken token) =>
        LyricsMatching.Rank(await client.SearchAsync(query, token).ConfigureAwait(false), LyricsMatching.Identify(song.Title, song.Author), duration).Take(20).ToArray();

    public Task SaveAsync(Song song, SavedLyrics lyrics, CancellationToken token) => cache.SaveAsync(song, lyrics, token);
}
