using Microsoft.Extensions.FileProviders;
using Microsoft.AspNetCore.DataProtection;
using MusicPlayer.Components;
using MusicPlayer.Services;
using YoutubeExplode;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
// The fixture host has no persisted sessions or accounts; keep its keys in memory.
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddScoped<LibraryService>();
builder.Services.AddScoped<LocalMusicSyncService>();
builder.Services.AddScoped<PlayerService>();
builder.Services.AddScoped<DownloadService>();
builder.Services.AddScoped<NavigationService>();
builder.Services.AddScoped<SharingService, SharingPrototypeService>();
builder.Services.AddKeyedSingleton<HttpClient>("discovery");
builder.Services.AddSingleton(sp =>
{
    var http = sp.GetRequiredKeyedService<HttpClient>("discovery");
    var youtube = new YoutubeClient(http);
    return new DiscoveryService(Path.Combine(Path.GetTempPath(), "NarHtaungLite-LiveDiscovery"),
        DiscoveryPlaylists.PublicTest,
        (id, token) => PlaylistReader.ReadAsync(youtube, http, id, token, maxTracks: 50),
        () => true, TimeProvider.System);
});
builder.Services.AddScoped(_ => new LyricsCache(Path.Combine(Path.GetTempPath(), "NarHtaungLite-LyricsPreview", Guid.NewGuid().ToString("N"))));
builder.Services.AddScoped(_ => new LrclibClient(new HttpClient(new PreviewLyricsHandler()), "NarHtaungLite-UiPreview/1.0 (https://github.com/ZyH12356d/Nar-Htaung-Lite)"));
builder.Services.AddScoped(sp => new LyricsService(sp.GetRequiredService<LrclibClient>(), sp.GetRequiredService<LyricsCache>()));
builder.Services.AddScoped(_ => new HttpClient(new PreviewHttpHandler()));
builder.Services.AddScoped(sp => new AppUpdateService(sp.GetRequiredService<HttpClient>(), null, ""));
builder.Services.AddScoped(sp => new YoutubeClient(sp.GetRequiredService<HttpClient>()));
var app = builder.Build();
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../MusicPlayer/wwwroot"));
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(root) });
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<PreviewApp>().AddInteractiveServerRenderMode();
app.Run();

internal sealed class PreviewHttpHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        Task.FromException<HttpResponseMessage>(new InvalidOperationException("This visual preview does not contact YouTube."));
}

namespace MusicPlayer { public class MauiProgram { } }
