namespace MusicPlayer.Models;

public enum SongSort { DateAdded, Title, Artist, Duration, RecentlyPlayed, FavoriteDate }

public readonly record struct LibraryOrder(SongSort Key, bool Descending)
{
    public static LibraryOrder Default(string view) => new(view switch
    {
        ListeningLibrary.Recent => SongSort.RecentlyPlayed,
        ListeningLibrary.Favorites => SongSort.FavoriteDate,
        _ => SongSort.DateAdded
    }, true);

    public IEnumerable<Song> Apply(IEnumerable<Song> songs)
    {
        var descending = Descending;
        IOrderedEnumerable<Song> Sort<T>(Func<Song, T> value, Func<Song, bool> unknown, IComparer<T>? comparer = null)
        {
            var knownFirst = songs.OrderBy(unknown);
            return descending ? knownFirst.ThenByDescending(value, comparer) : knownFirst.ThenBy(value, comparer);
        }
        var order = Key switch
        {
            SongSort.Title => Sort(s => s.Title, s => string.IsNullOrWhiteSpace(s.Title), StringComparer.CurrentCultureIgnoreCase),
            SongSort.Artist => Sort(s => s.Author, s => string.IsNullOrWhiteSpace(s.Author) || s.Author == "Unknown artist", StringComparer.CurrentCultureIgnoreCase),
            SongSort.Duration => Sort(s => s.DurationMs, s => s.DurationMs <= 0),
            SongSort.RecentlyPlayed => Sort(s => s.LastPlayedAt, s => s.LastPlayedAt <= 0),
            SongSort.FavoriteDate => Sort(s => s.FavoriteAt, s => s.FavoriteAt <= 0),
            _ => Sort(s => s.AddedAtUtcTicks, s => false)
        };
        return order.ThenBy(s => s.Id, StringComparer.Ordinal);
    }
}

public static class ListeningLibrary
{
    public const string Favorites = "favorites";
    public const string Recent = "recent";
    public static bool IsBuiltIn(string? id) => id is Favorites or Recent;
    public static string Name(string id) => id == Favorites ? "Favorites" : "Recently played";
    public static IEnumerable<Song> Tracks(IEnumerable<Song> songs, string id) => id == Favorites
        ? songs.Where(s => s.FavoriteAt > 0).OrderByDescending(s => s.FavoriteAt)
        : songs.Where(s => s.LastPlayedAt > 0).OrderByDescending(s => s.LastPlayedAt).Take(100);
}
