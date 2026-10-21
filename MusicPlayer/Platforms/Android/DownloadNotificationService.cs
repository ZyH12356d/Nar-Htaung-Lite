using Android.App;
using Android.Content;
using AndroidX.Core.App;
using DownloadStatus = MusicPlayer.Models.DownloadStatus;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

public sealed class DownloadNotificationService : IDownloadNotificationService
{
    internal const string ChannelId = "music_downloads";
    internal const int NotificationId = 1002;
    internal const string ItemIdExtra = "download_item_id";
    private readonly Context _context = Platform.AppContext;

    public async Task<bool> EnsurePermissionAsync()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return true;
        var status = await Permissions.CheckStatusAsync<NotificationPermission>();
        if (status != PermissionStatus.Granted)
            status = await Permissions.RequestAsync<NotificationPermission>();
        return status == PermissionStatus.Granted;
    }

    internal static void EnsureChannel(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26)) return;
        using var channel = new NotificationChannel(ChannelId, "Downloads", NotificationImportance.Low)
        {
            Description = "The song being downloaded and its progress"
        };
        (context.GetSystemService(Context.NotificationService) as NotificationManager)?.CreateNotificationChannel(channel);
    }

    public void Update(DownloadNotificationState? state)
    {
        if (state is null) { DownloadForegroundService.Clear(); return; }
        EnsureChannel(_context);
        using var open = PendingIntent.GetActivity(_context, 20,
            new Intent(_context, typeof(MainActivity)).AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop),
            PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
        using var builder = new NotificationCompat.Builder(_context, ChannelId);
        builder.SetSmallIcon(Resource.Drawable.ic_stat_music);
        builder.SetContentTitle(state.Title);
        var status = state.Status switch
        {
            DownloadStatus.Downloading => $"Downloading · {state.Progress}%",
            DownloadStatus.Paused => $"Paused · {state.Progress}%",
            DownloadStatus.Saving => "Saving audio",
            DownloadStatus.Waiting => "Queued",
            _ => "Preparing audio"
        };
        builder.SetContentText($"{status} · {state.Author}");
        builder.SetSubText($"{state.PendingCount} {(state.PendingCount == 1 ? "track" : "tracks")} remaining");
        builder.SetProgress(100, state.Progress, state.Status is DownloadStatus.Processing or DownloadStatus.Saving or DownloadStatus.Waiting);
        builder.SetContentIntent(open);
        builder.SetOnlyAlertOnce(true);
        builder.SetShowWhen(false);
        builder.SetOngoing(state.IsRunning);
        builder.SetCategory(NotificationCompat.CategoryProgress);
        builder.SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate);
        if (state.Status != DownloadStatus.Saving)
        {
            var paused = state.Status == DownloadStatus.Paused;
            using var toggle = ActionIntent(paused ? DownloadActions.Resume : DownloadActions.Pause, state.ItemId);
            using var cancel = ActionIntent(DownloadActions.Cancel, state.ItemId);
            builder.AddAction(paused ? global::Android.Resource.Drawable.IcMediaPlay : global::Android.Resource.Drawable.IcMediaPause,
                paused ? "Resume" : "Pause", toggle);
            builder.AddAction(global::Android.Resource.Drawable.IcMenuCloseClearCancel, "Cancel", cancel);
        }
        DownloadForegroundService.Publish(builder.Build() ?? throw new InvalidOperationException("Could not create the download notification."), state.IsRunning);
    }

    private PendingIntent ActionIntent(string action, string itemId)
    {
        var intent = new Intent(_context, typeof(DownloadActionReceiver)).SetAction(action)
            .SetData(global::Android.Net.Uri.Parse($"narhtaung://download/{itemId}/{action}"))!
            .PutExtra(ItemIdExtra, itemId);
        return PendingIntent.GetBroadcast(_context, 21, intent, PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent)!;
    }

    public sealed class NotificationPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(33)
                ? new[] { (global::Android.Manifest.Permission.PostNotifications, true) } : Array.Empty<(string, bool)>();
    }
}
