using MusicPlayer.Models;
using MusicPlayer.Services;

internal static class DownloadPresentationRegression
{
    public static Task OrderingAsync()
    {
        var oldestFirst = new[]
        {
            new DownloadItem { Title = "First saved", Status = DownloadStatus.Completed },
            new DownloadItem { Title = "Paused", Status = DownloadStatus.Paused },
            new DownloadItem { Title = "Failed", Status = DownloadStatus.Failed },
            new DownloadItem { Title = "Waiting first", Status = DownloadStatus.Waiting },
            new DownloadItem { Title = "Running", Status = DownloadStatus.Downloading },
            new DownloadItem { Title = "Waiting next", Status = DownloadStatus.Waiting }
        };
        var source = oldestFirst.Reverse().ToArray();
        var queue = DownloadListSnapshot.Create(source, "Queue");
        Check(queue.Items.SequenceEqual(new[] { oldestFirst[4], oldestFirst[1], oldestFirst[2], oldestFirst[3], oldestFirst[5] }),
            "The running download was not first, or other requests lost their original order.");
        Check(queue.PendingCount == 4 && queue.PausedCount == 1 && queue.SavedCount == 1 && queue.FailedCount == 1 &&
            queue.QueueCount == 5 && queue.CanPause && queue.CanCancel && queue.CanClear, "Queue counts or controls were wrong.");
        oldestFirst[4].Status = DownloadStatus.Completed;
        oldestFirst[3].Status = DownloadStatus.Processing;
        Check(DownloadListSnapshot.Create(source, "Queue").Items.SequenceEqual(new[] { oldestFirst[3], oldestFirst[1], oldestFirst[2], oldestFirst[5] }),
            "Completion did not remove the finished download and promote the next transfer.");
        Check(DownloadListSnapshot.Create(source, "Saved").Items.SequenceEqual(new[] { oldestFirst[0], oldestFirst[4] }),
            "Completed items did not enter Saved in request order.");
        Check(DownloadListSnapshot.Create(source, "Paused").Items.Single() == oldestFirst[1] &&
            DownloadListSnapshot.Create(source, "Failed").Items.Single() == oldestFirst[2] &&
            DownloadListSnapshot.Create(source, "Active").Items.SequenceEqual(new[] { oldestFirst[3], oldestFirst[5] }),
            "Status filters included unrelated downloads.");
        oldestFirst[2].Status = DownloadStatus.Waiting;
        Check(DownloadListSnapshot.Create(source, "Queue").Items.IndexOf(oldestFirst[2]) == 2,
            "Retrying an entry changed its original request order.");

        var playlist = Enumerable.Range(1, 1000).Select(i => new DownloadItem { Title = i.ToString(), Status = DownloadStatus.Waiting }).Reverse().ToArray();
        var large = DownloadListSnapshot.Create(playlist, "Queue");
        Check(large.Items.Count == 1000 && large.Items[0].Title == "1" && large.Items[^1].Title == "1000",
            "A large playlist was reversed or lost entries.");
        return Task.CompletedTask;
    }

    public static async Task ProgressBacklogAsync()
    {
        using var release = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivered = new List<double>();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            blocked.SetResult();
            release.Wait(TimeSpan.FromSeconds(10));
        });
        await blocked.Task;
        try
        {
            var progress = new DownloadProgress(value =>
            {
                Check(MainThread.IsMainThread, "Download progress escaped the UI thread.");
                delivered.Add(value);
            });
            await Task.Run(() =>
            {
                for (var i = 0; i <= 50000; i++) progress.Report(i / 50000d);
            }).WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.Set(); }
        await MainThread.InvokeOnMainThreadAsync(() => { });
        Check(delivered.Count == 1 && delivered[0] == 1,
            "A busy UI accumulated transfer callbacks or lost the final progress value.");
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
