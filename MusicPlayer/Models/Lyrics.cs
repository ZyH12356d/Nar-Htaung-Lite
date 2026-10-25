using System.Text.Json.Serialization;

namespace MusicPlayer.Models;

public sealed class LyricsRecord
{
    public long Id { get; set; }
    public string TrackName { get; set; } = "";
    public string ArtistName { get; set; } = "";
    public string AlbumName { get; set; } = "";
    public double Duration { get; set; }
    public bool Instrumental { get; set; }
    public string? PlainLyrics { get; set; }
    public string? SyncedLyrics { get; set; }

    [JsonIgnore] public bool HasLyrics => Instrumental || !string.IsNullOrWhiteSpace(PlainLyrics) || !string.IsNullOrWhiteSpace(SyncedLyrics);
}

public sealed class SavedLyrics
{
    public LyricsRecord Record { get; set; } = new();
    // Positive delay makes lyrics appear later, for example after a music video's intro.
    public double DelaySeconds { get; set; }
    public bool UserSelected { get; set; }
}

public sealed record LyricLine(double Seconds, string Text);
public sealed record LyricsIdentity(string Title, string Artist);
public sealed record LyricsCandidate(LyricsRecord Record, double Score, bool CanAutoMatch);
public sealed record LyricsLookup(SavedLyrics? Match, IReadOnlyList<LyricsCandidate> Candidates);
public sealed record LyricsSource(string Title, string Artist, string Description = "");
