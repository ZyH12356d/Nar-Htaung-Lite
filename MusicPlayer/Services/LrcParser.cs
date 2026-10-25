using System.Globalization;
using System.Text.RegularExpressions;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

public static class LrcParser
{
    private static readonly Regex Stamp = new(@"\[(\d{1,4}):([0-5]\d)(?:[.:](\d{1,3}))?\]", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex Offset = new(@"\[offset:\s*([+-]?\d+)\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    private static readonly Regex WordStamp = new(@"<\d{1,4}:[0-5]\d(?:\.\d{1,3})?>", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    public static IReadOnlyList<LyricLine> Parse(string? lrc)
    {
        if (string.IsNullOrWhiteSpace(lrc)) return Array.Empty<LyricLine>();
        var offsetMatch = Offset.Match(lrc);
        var offset = offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out var milliseconds) ? milliseconds / 1000d : 0;
        var result = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var stamps = Stamp.Matches(line);
            if (stamps.Count == 0 || stamps[0].Index != 0) continue;
            var end = 0;
            var times = new List<double>();
            foreach (Match stamp in stamps)
            {
                if (stamp.Index != end) break;
                end = stamp.Index + stamp.Length;
                var fraction = stamp.Groups[3].Success ? double.Parse("0." + stamp.Groups[3].Value, CultureInfo.InvariantCulture) : 0;
                times.Add(int.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(stamp.Groups[2].Value, CultureInfo.InvariantCulture) + fraction + offset);
            }
            var text = WordStamp.Replace(line[end..], "").Trim();
            foreach (var time in times) result.Add(new LyricLine(Math.Max(0, time), text));
        }
        // Simultaneous vocals share one active line; preserve authored order within that time.
        return result.OrderBy(l => l.Seconds).GroupBy(l => l.Seconds)
            .Select(g => new LyricLine(g.Key, string.Join("\n", g.Select(l => l.Text).Distinct()))).ToArray();
    }

    public static int ActiveIndex(IReadOnlyList<LyricLine> lines, double playbackSeconds, double delaySeconds = 0)
    {
        var time = playbackSeconds - delaySeconds;
        var low = 0;
        var high = lines.Count - 1;
        while (low <= high)
        {
            var middle = low + (high - low) / 2;
            if (lines[middle].Seconds <= time) low = middle + 1;
            else high = middle - 1;
        }
        return high;
    }
}
