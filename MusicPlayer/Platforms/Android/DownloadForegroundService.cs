using Android.App;
using Android.Content;
using Android.OS;
using AndroidX.Core.App;
using Microsoft.Extensions.DependencyInjection;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

[Service(Enabled = true, Exported = false, ForegroundServiceType = global::Android.Content.PM.ForegroundService.TypeDataSync)]
public sealed class DownloadForegroundService : Service
{
    private static DownloadForegroundService? _instance;
    private static Notification? _notification;
    private static bool _running;
    private const int NotificationId = DownloadNotificationService.NotificationId;

    public static void Publish(Notification notification, bool running)
    {
        _notification = notification;
        _running = running;
        var context = Platform.AppContext;
        if (_instance is { } service) service.UpdateNotification(notification, running);
        else
        {
            (context.GetSystemService(Context.NotificationService) as NotificationManager)?.Notify(NotificationId, notification);
            if (!running) return;
            var intent = new Intent(context, typeof(DownloadForegroundService));
            if (OperatingSystem.IsAndroidVersionAtLeast(26)) context.StartForegroundService(intent);
            else context.StartService(intent);
        }
    }

    private void Promote(Notification notification)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            StartForeground(NotificationId, notification, global::Android.Content.PM.ForegroundService.TypeDataSync);
        else StartForeground(NotificationId, notification);
    }
    private void UpdateNotification(Notification notification, bool running)
    {
        if (running) Promote(notification);
        else
        {
            StopForeground(StopForegroundFlags.Detach);
            (GetSystemService(Context.NotificationService) as NotificationManager)?.Notify(NotificationId, notification);
        }
    }
    public override IBinder? OnBind(Intent? intent) => null;
    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        _instance = this;
        Promote(_notification ?? FallbackNotification());
        if (_notification is null)
        {
            StopForeground(StopForegroundFlags.Remove);
            StopSelf(startId);
        }
        else if (!_running) UpdateNotification(_notification, false);
        return StartCommandResult.NotSticky;
    }
    public static void Clear()
    {
        _notification = null;
        _running = false;
        if (_instance is { } service)
        {
            // Clear the instance immediately: a newly queued download must start a fresh service.
            _instance = null;
            service.StopForeground(StopForegroundFlags.Remove);
            service.StopSelf();
        }
        (Platform.AppContext.GetSystemService(Context.NotificationService) as NotificationManager)?.Cancel(NotificationId);
    }
    public override void OnTimeout(int startId, global::Android.Content.PM.ForegroundService fgsType)
    {
        IPlatformApplication.Current?.Services.GetRequiredService<DownloadService>().PauseAll();
        StopForeground(StopForegroundFlags.Detach);
        StopSelf(startId);
    }
    public override void OnDestroy()
    {
        if (ReferenceEquals(_instance, this)) _instance = null;
        base.OnDestroy();
    }
    private Notification FallbackNotification()
    {
        DownloadNotificationService.EnsureChannel(this);
        using var builder = new NotificationCompat.Builder(this, DownloadNotificationService.ChannelId);
        builder.SetSmallIcon(Resource.Drawable.ic_stat_music);
        builder.SetContentTitle("Nar Htaung Lite");
        builder.SetContentText("Preparing download");
        builder.SetOngoing(true);
        builder.SetOnlyAlertOnce(true);
        return builder.Build() ?? throw new InvalidOperationException("Could not create the download service notification.");
    }
}
