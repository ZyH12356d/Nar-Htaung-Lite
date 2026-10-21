using Android.App;
using Android.Content;
using Microsoft.Extensions.DependencyInjection;
using MusicPlayer.Services;

namespace MusicPlayer.Platforms.Android;

[BroadcastReceiver(Enabled = true, Exported = false)]
public sealed class DownloadActionReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        var action = intent?.Action;
        var id = intent?.GetStringExtra(DownloadNotificationService.ItemIdExtra);
        if (!DownloadActions.IsSupported(action) || string.IsNullOrEmpty(id)) return;
        var pending = GoAsync();
        _ = ExecuteAsync(action!, id, pending);
    }
    private static async Task ExecuteAsync(string action, string itemId, PendingResult? pending)
    {
        try
        {
            var services = IPlatformApplication.Current?.Services;
            if (services is not null)
                await services.GetRequiredService<DownloadService>().HandleNotificationActionAsync(action, itemId);
        }
        catch (Exception ex) { Console.WriteLine($"Could not handle download notification action: {ex.Message}"); }
        finally { pending?.Finish(); }
    }
}
