namespace MusicPlayer.Models;

// The service stores newest first. Display requests oldest first, with the running transfer
// ahead of the queue. Progress updates do not change this snapshot or its ordering.
public sealed record DownloadListSnapshot(
    List<DownloadItem> Items, int QueueCount, int PendingCount, int PausedCount,
    int SavedCount, int FailedCount, bool CanPause, bool CanCancel, bool CanClear)
{
    public static DownloadListSnapshot Create(IEnumerable<DownloadItem> newestFirst, string filter)
    {
        var requests = newestFirst.Reverse().ToArray();
        var visible = requests.Where(item => filter switch
        {
            "Active" => item.IsPending && !item.CanResume,
            "Paused" => item.CanResume,
            "Saved" => item.Status == DownloadStatus.Completed,
            "Failed" => item.Status == DownloadStatus.Failed,
            _ => item.Status != DownloadStatus.Completed
        }).OrderBy(item => item.Status is DownloadStatus.Processing or DownloadStatus.Downloading or DownloadStatus.Saving ? 0 : 1).ToList();
        return new(visible, requests.Count(d => d.Status != DownloadStatus.Completed),
            requests.Count(d => d.IsPending), requests.Count(d => d.CanResume),
            requests.Count(d => d.Status == DownloadStatus.Completed), requests.Count(d => d.Status == DownloadStatus.Failed),
            requests.Any(d => d.CanPause), requests.Any(d => d.CanCancel), requests.Any(d => !d.IsPending));
    }
}
