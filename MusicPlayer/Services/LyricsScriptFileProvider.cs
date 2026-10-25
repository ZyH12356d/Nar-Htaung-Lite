using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace MusicPlayer.Services;

// Keep the interop module paired with the component assembly during Android fast deployment.
// Expose this one resource only; all other assets still use the normal WebView provider.
public sealed class LyricsScriptFileProvider : IFileProvider
{
    public IFileInfo GetFileInfo(string subpath) => subpath.TrimStart('/') == "lyrics.js"
        ? new ScriptFileInfo() : new NotFoundFileInfo(subpath);
    public IDirectoryContents GetDirectoryContents(string subpath) => NotFoundDirectoryContents.Singleton;
    public IChangeToken Watch(string filter) => NullChangeToken.Singleton;

    private sealed class ScriptFileInfo : IFileInfo
    {
        public bool Exists => true;
        public bool IsDirectory => false;
        public string Name => "lyrics.js";
        public string? PhysicalPath => null;
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Length { get { using var stream = CreateReadStream(); return stream.Length; } }
        public Stream CreateReadStream() => typeof(LyricsScriptFileProvider).Assembly
            .GetManifestResourceStream("MusicPlayer.Lyrics.js")
            ?? throw new InvalidOperationException("The lyrics interop module is missing.");
    }
}
