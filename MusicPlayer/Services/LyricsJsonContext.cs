using System.Text.Json.Serialization;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(LyricsRecord))]
[JsonSerializable(typeof(List<LyricsRecord>))]
[JsonSerializable(typeof(SavedLyrics))]
[JsonSerializable(typeof(LyricsIdentity))]
internal partial class LyricsJsonContext : JsonSerializerContext;
