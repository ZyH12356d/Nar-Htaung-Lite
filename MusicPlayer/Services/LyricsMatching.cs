using System.Text;
using System.Text.RegularExpressions;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

public static class LyricsMatching
{
    private static Regex Pattern(string value) => new(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Decoration = Pattern(@"[\(\[]\s*(?:(?:official\s*)?(?:music\s*video|lyric(?:s)?(?:\s*video)?|audio|video|mv)|official|HD|4K)\s*[\)\]]|\s+\b(?:official\s+(?:music\s*video|lyric(?:s)?(?:\s*video)?|audio|video|mv))\b");
    private static readonly Regex ChannelSuffix = Pattern(@"\s*(?:-\s*Topic|Official(?:\s+(?:Channel|Music))?)\s*$");
    private static readonly Regex Spaces = Pattern(@"\s+");
    private static readonly Regex Separator = Pattern(@"\s+[-–—|]\s+");
    private static readonly Regex Collaboration = Pattern(@"\s+(?:x|feat\.?|ft\.?|featuring|and)\s+|\s*[&,·]\s*");
    private static readonly Regex Versions = Pattern(@"\b(live|acoustic|remix|cover|instrumental|karaoke|sped\s*up|slowed|remaster(?:ed)?)\b");

    public static string CleanTitle(string title) => Spaces.Replace(Decoration.Replace(title, " "), " ").Trim(' ', '-', '–', '—', '|', '*', '"', '\\');
    public static string CleanArtist(string artist) => ChannelSuffix.Replace(artist, "").Trim();

    // Keep Myanmar combining marks. Removing all marks would change the meaning of Burmese text.
    public static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormC).ToLowerInvariant()
        .Where(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark));

    private static string ArtistKey(string value) => string.Join("|", Collaboration.Split(CleanArtist(value)).Select(Normalize).Where(v => v.Length > 0).OrderBy(v => v, StringComparer.Ordinal));
    private static string VersionKey(string value) => string.Join("|", Versions.Matches(value).Select(m => Normalize(m.Value)).Distinct().OrderBy(v => v, StringComparer.Ordinal));

    public static IReadOnlyList<LyricsIdentity> Identify(string title, string channel, string description = "")
    {
        var cleaned = CleanTitle(title);
        var artist = CleanArtist(channel);
        if (Normalize(artist) is "unknownartist" or "unknown") artist = "";
        var identities = new List<LyricsIdentity>();
        var parts = Separator.Split(cleaned, 2);
        if (parts.Length == 2)
        {
            identities.Add(new(parts[1].Trim(), parts[0].Trim()));
            identities.Add(new(parts[0].Trim(), parts[1].Trim()));
        }
        identities.Add(new(cleaned, artist));
        // Auto-generated YouTube music descriptions use “Track · Artist”. Only that
        // structured credit is trusted; arbitrary prose/channel names aren't invented artists.
        foreach (var line in description.Split('\n').Take(12))
        {
            var credits = line.Split('·', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (credits.Length >= 2 && credits.Length <= 5 && credits.All(c => c.Length < 160))
                identities.Add(new(CleanTitle(credits[0]), string.Join(" & ", credits.Skip(1))));
        }
        return identities.Where(i => !string.IsNullOrWhiteSpace(i.Title)).Distinct().Take(5).ToArray();
    }

    public static IReadOnlyList<LyricsCandidate> Rank(IEnumerable<LyricsRecord> records, IReadOnlyList<LyricsIdentity> identities, double duration)
    {
        return records.Where(r => r.Id > 0 && r.HasLyrics).DistinctBy(r => r.Id).Select(record =>
        {
            var delta = duration > 0 && double.IsFinite(duration) && record.Duration > 0 ? Math.Abs(duration - record.Duration) : double.PositiveInfinity;
            var bestScore = 0d;
            var auto = false;
            foreach (var identity in identities)
            {
                var title = Normalize(CleanTitle(identity.Title));
                var target = Normalize(CleanTitle(record.TrackName));
                var exactTitle = title.Length > 0 && title == target;
                var exactArtist = ArtistKey(identity.Artist).Length > 0 && ArtistKey(identity.Artist) == ArtistKey(record.ArtistName);
                var sameVersion = VersionKey(identity.Title) == VersionKey(record.TrackName);
                var score = (exactTitle ? 60 : title.Length > 2 && target.Length > 2 && (target.Contains(title) || title.Contains(target)) ? 25 : 0)
                    + (exactArtist ? 25 : 0) + (delta <= 2 ? 15 : delta <= 8 ? 7 : 0) - (sameVersion ? 0 : 40);
                bestScore = Math.Max(bestScore, score);
                auto |= exactTitle && exactArtist && sameVersion && delta <= 2;
            }
            return new LyricsCandidate(record, bestScore, auto);
        }).OrderByDescending(c => c.Score).ThenByDescending(c => !string.IsNullOrWhiteSpace(c.Record.SyncedLyrics)).ThenBy(c => c.Record.Id).ToArray();
    }
}
