using YoutubeExplode.Videos.Streams;

namespace MusicPlayer.Services;

internal static class AudioDownloadPolicy
{
    // Keep the original, highest-bitrate M4A stream. Reducing its bitrate would lose audio data.
    public static AudioOnlyStreamInfo Select(IEnumerable<AudioOnlyStreamInfo> streams) =>
        streams.Where(stream => stream.Container == Container.Mp4)
            .OrderByDescending(stream => stream.Bitrate)
            .FirstOrDefault()
        ?? throw new InvalidOperationException("No downloadable M4A audio stream is available for this video.");
}
