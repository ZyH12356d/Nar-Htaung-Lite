using System.Buffers.Binary;
using System.Text;
using MusicPlayer.Services;
using YoutubeExplode.Videos.Streams;

internal static class AudioStorageRegression
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio-source.m4a");
    private static byte[] Cover => Convert.FromBase64String(ArtworkRegression.DataUrl.Split(',')[1]);

    public static Task HighestQualityAsync()
    {
        var lower = Stream(Container.Mp4, 96_000, 100_000);
        var highest = Stream(Container.Mp4, 256_000, 300_000);
        var medium = Stream(Container.Mp4, 128_000, 150_000);
        var otherCodec = Stream(Container.WebM, 320_000, 400_000);
        Check(ReferenceEquals(AudioDownloadPolicy.Select(new[] { lower, highest, medium, otherCodec }), highest),
            "Storage optimization selected a lower-bitrate stream or an unsupported container.");
        try { AudioDownloadPolicy.Select(new[] { otherCodec }); throw new Exception("An unsupported stream was silently converted."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("M4A")) { }
        return Task.CompletedTask;
    }

    public static async Task MetadataPreservesAudioAsync()
    {
        using var files = new DownloadCase();
        var originalAudio = ReadAudioPayload(Fixture);
        Check(originalAudio.Length > 0, "The AAC fixture contains no media payload.");
        await files.Save(path =>
        {
            File.Copy(Fixture, path);
            return Task.CompletedTask;
        }, path =>
        {
            AudioFileMetadata.Write(path, "Saved title", "Saved artist", new CoverArt(Cover, "image/png"));
            return Task.CompletedTask;
        });
        Check(files.MetadataErrors.Count == 0 && ReadAudioPayload(files.Destination).SequenceEqual(originalAudio),
            "Writing compact metadata changed the encoded audio bytes.");
        using var saved = TagLib.File.Create(files.Destination);
        using var source = TagLib.File.Create(Fixture);
        Check(saved.Tag.Title == "Saved title" && saved.Tag.FirstPerformer == "Saved artist" && saved.Tag.Pictures.Length == 1,
            "Compact metadata lost the song's title, artist, or cover.");
        Check(saved.Properties.Duration == source.Properties.Duration && saved.Properties.AudioSampleRate == source.Properties.AudioSampleRate &&
            saved.Properties.AudioChannels == source.Properties.AudioChannels, "Metadata writing changed the audio format or duration.");
        Check(saved.Tag.Pictures.Single().Data.Count <= AudioFileMetadata.MaximumEmbeddedArtworkBytes, "An oversized cover was embedded.");
        files.AssertClean();
    }

    public static async Task ArtworkOverheadAsync()
    {
        using var files = new DownloadCase();
        var largeCover = new byte[2 * 1024 * 1024];
        Cover.CopyTo(largeCover, 0);
        var baseline = Path.Combine(files.Root, "full-cover.m4a");
        File.Copy(Fixture, baseline);
        using (var tags = TagLib.File.Create(baseline))
        {
            tags.Tag.Pictures = new TagLib.IPicture[] { new TagLib.Picture(new TagLib.ByteVector(largeCover))
                { Type = TagLib.PictureType.FrontCover, MimeType = "image/png" } };
            tags.Save();
        }
        await files.Save(path =>
        {
            File.Copy(Fixture, path);
            return Task.CompletedTask;
        }, path =>
        {
            AudioFileMetadata.Write(path, "Title", "Artist", new CoverArt(largeCover, "image/png"));
            return Task.CompletedTask;
        });
        // The desktop image substitute keeps bytes unchanged, so an image still over budget is omitted.
        using var compact = TagLib.File.Create(files.Destination);
        Check(files.MetadataErrors.Count == 0 && compact.Tag.Pictures.Sum(p => p.Data.Count) <= AudioFileMetadata.MaximumEmbeddedArtworkBytes,
            "Large original artwork bypassed the embedded image budget.");
        Check(new FileInfo(files.Destination).Length < new FileInfo(baseline).Length - 1024 * 1024,
            "The large-cover fixture did not remove avoidable artwork overhead.");
        Check(ReadAudioPayload(files.Destination).SequenceEqual(ReadAudioPayload(Fixture)), "Artwork optimization changed AAC audio bytes.");
        Console.WriteLine($"  Artwork fixture: full cover {new FileInfo(baseline).Length:N0} bytes; bounded metadata {new FileInfo(files.Destination).Length:N0} bytes; identical AAC payload.");
        files.AssertClean();
    }

    public static async Task MetadataFailureAsync()
    {
        using var files = new DownloadCase();
        const string original = "Simulated unsupported audio payload";
        await files.Save(path => File.WriteAllTextAsync(path, original), path =>
        {
            AudioFileMetadata.Write(path, "Title", "Artist", null);
            return Task.CompletedTask;
        });
        Check(files.MetadataErrors.Count == 1 && await File.ReadAllTextAsync(files.Destination) == original,
            "A real metadata failure damaged the original download.");
        files.AssertClean();
    }

    private static AudioOnlyStreamInfo Stream(Container container, long bitrate, long bytes) => new(
        "https://example.test/audio", container, new FileSize(bytes), new Bitrate(bitrate),
        container == Container.Mp4 ? "mp4a.40.2" : "opus", null, true);

    // MP4 stores the encoded audio samples in mdat atoms. Compare those bytes, not the changed tags.
    private static byte[] ReadAudioPayload(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var audio = new MemoryStream();
        for (var offset = 0; offset < bytes.Length;)
        {
            Check(bytes.Length - offset >= 8, "Invalid MP4 atom header.");
            long length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset, 4));
            var header = 8;
            if (length == 1)
            {
                Check(bytes.Length - offset >= 16, "Invalid extended MP4 atom header.");
                length = BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(offset + 8, 8));
                header = 16;
            }
            if (length == 0) length = bytes.Length - offset;
            Check(length >= header && length <= bytes.Length - offset, "Invalid MP4 atom length.");
            if (Encoding.ASCII.GetString(bytes, offset + 4, 4) == "mdat")
                audio.Write(bytes, offset + header, (int)length - header);
            offset += (int)length;
        }
        return audio.ToArray();
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
