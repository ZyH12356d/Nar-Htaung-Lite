namespace MusicPlayer.Services;

internal static class AudioFileMetadata
{
    internal const int MaximumEmbeddedArtworkBytes = 128 * 1024;

    public static void Write(string path, string title, string author, CoverArt? artwork)
    {
        // Compact only the image. TagLib rewrites metadata without decoding or encoding audio.
        var thumbnail = artwork is null ? null : CoverThumbnail.Create(artwork);
        if (thumbnail is not null && (thumbnail.Bytes.Length > MaximumEmbeddedArtworkBytes ||
            thumbnail.MimeType is not ("image/jpeg" or "image/png")))
            thumbnail = null;

        using var file = TagLib.File.Create(path);
        file.Tag.Title = title;
        file.Tag.Performers = new[] { author };
        file.Tag.AlbumArtists = new[] { author };
        file.Tag.Album = author;
        file.Tag.Pictures = thumbnail is null ? Array.Empty<TagLib.IPicture>() : new TagLib.IPicture[]
        {
            new TagLib.Picture(new TagLib.ByteVector(thumbnail.Bytes))
            {
                Type = TagLib.PictureType.FrontCover,
                Description = "Cover",
                MimeType = thumbnail.MimeType
            }
        };
        file.Save();
    }
}
