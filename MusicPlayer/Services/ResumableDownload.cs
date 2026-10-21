namespace MusicPlayer.Services;

internal sealed record DownloadSource(Stream Stream, long Length, string Identity) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Stream.DisposeAsync();
}

internal sealed class ResumableDownload
{
    private string? _identity;
    public string Path { get; }
    public ResumableDownload(string root) => Path = System.IO.Path.Combine(root, ".downloads", $"{Guid.NewGuid():N}.partial.m4a");

    public async Task CopyAsync(DownloadSource source, IProgress<double> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Length <= 0) throw new InvalidDataException("The audio stream is empty.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        await using var output = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read,
            65536, FileOptions.Asynchronous);
        if (_identity != source.Identity || output.Length > source.Length || !source.Stream.CanSeek)
            output.SetLength(0);
        _identity = source.Identity;
        var position = output.Length;
        if (source.Stream.CanSeek) source.Stream.Seek(position, SeekOrigin.Begin);
        output.Position = position;
        progress.Report((double)position / source.Length);
        var buffer = new byte[65536];
        while (position < source.Length)
        {
            var read = await source.Stream.ReadAsync(buffer, 0,
                (int)Math.Min(buffer.Length, source.Length - position), cancellationToken);
            if (read == 0) throw new HttpRequestException("The audio download ended before the complete file was received.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            position += read;
            progress.Report((double)position / source.Length);
        }
        await output.FlushAsync(cancellationToken);
    }

    public Task DeleteAsync() => Task.Run(() => File.Delete(Path));
}
