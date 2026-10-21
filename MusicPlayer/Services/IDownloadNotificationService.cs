using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed record DownloadNotificationState(string ItemId, string Title, string Author,
    DownloadStatus Status, int Progress, int PendingCount)
{
    public bool IsRunning => Status is DownloadStatus.Waiting or DownloadStatus.Processing or DownloadStatus.Downloading or DownloadStatus.Saving;
    public static DownloadNotificationState? From(IEnumerable<DownloadItem> downloads)
    {
        var pending = downloads.Where(d => d.IsPending).ToArray();
        var item = pending.LastOrDefault(d => d.Status is DownloadStatus.Processing or DownloadStatus.Downloading or DownloadStatus.Saving)
            ?? pending.LastOrDefault(d => d.Status == DownloadStatus.Waiting) ?? pending.LastOrDefault();
        return item is null ? null : new(item.Id, item.Title, item.Author, item.Status,
            (int)Math.Clamp(item.Progress, 0, 100), pending.Length);
    }
}

public interface IDownloadNotificationService
{
    Task<bool> EnsurePermissionAsync();
    void Update(DownloadNotificationState? state);
}

public sealed class StubDownloadNotificationService : IDownloadNotificationService
{
    public Task<bool> EnsurePermissionAsync() => Task.FromResult(true);
    public void Update(DownloadNotificationState? state) { }
}

public static class DownloadActions
{
    public const string Pause = "MusicPlayer.Download.Pause";
    public const string Resume = "MusicPlayer.Download.Resume";
    public const string Cancel = "MusicPlayer.Download.Cancel";
    public static bool IsSupported(string? action) => action is Pause or Resume or Cancel;
}
