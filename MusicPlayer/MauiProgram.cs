using System.Reflection;
using Microsoft.Extensions.Logging;
using NarHtaungLite.Models.Updates;

namespace MusicPlayer
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            builder.Services.AddMauiBlazorWebView();

#if DEBUG
    		builder.Services.AddBlazorWebViewDeveloperTools();
    		builder.Logging.AddDebug();
#endif
            builder.Services.AddSingleton(_ => new HttpClient());
            // The app saves M4A audio. Exclude unused formats before YoutubeExplode probes them.
            // YoutubeExplode still manages its supported clients' request headers.
            builder.Services.AddKeyedSingleton<HttpClient>("youtube", (_, _) =>
                new HttpClient(new Services.YoutubeAudioHttpHandler(new HttpClientHandler())));
            builder.Services.AddSingleton(sp => new YoutubeExplode.YoutubeClient(
                sp.GetRequiredKeyedService<HttpClient>("youtube")));
            builder.Services.AddSingleton<MusicPlayer.Services.PlayerService>();
            builder.Services.AddSingleton<MusicPlayer.Services.DownloadService>();
            builder.Services.AddSingleton<MusicPlayer.Services.CoverArtService>();
            builder.Services.AddSingleton<MusicPlayer.Services.NavigationService>();
            builder.Services.AddSingleton<MusicPlayer.Services.LibraryService>();
            builder.Services.AddSingleton<Services.LocalMusicSyncService>();
            var authServer = SharingUri("SharingAuthUrl") ??
#if ANDROID
                new Uri("http://nar-htaung-api.runasp.net");
#else
                new Uri("http://nar-htaung-api.runasp.net");
#endif
            builder.Services.AddKeyedSingleton<HttpClient>("app-updates", (_, _) =>
                new HttpClient { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 64 * 1024 });
            builder.Services.AddSingleton(sp => new Services.AppUpdateService(
                sp.GetRequiredKeyedService<HttpClient>("app-updates"),
#if ANDROID
                UpdatePlatform.Android,
#elif WINDOWS
                UpdatePlatform.Windows,
#else
                null,
#endif
                AppInfo.Current.VersionString,
#if ANDROID
                int.TryParse(AppInfo.Current.BuildString, out var versionCode) ? versionCode : null,
#else
                null,
#endif
                Uri.TryCreate(BuildSetting("AppUpdateFeedUrl"), UriKind.Absolute, out var releaseFeed) &&
                    (releaseFeed.Scheme == "https" || (releaseFeed.Scheme == "http" && releaseFeed.IsLoopback)) ? releaseFeed : null,
                backend: authServer));
            builder.Services.AddSingleton(sp =>
            {
                var youtube = sp.GetRequiredService<YoutubeExplode.YoutubeClient>();
                var http = sp.GetRequiredService<HttpClient>();
                var defaults = Services.DiscoveryPlaylists.PublicTest;
                var weekly = BuildSetting("DiscoveryWeeklyPlaylistId");
                return new Services.DiscoveryService(Path.Combine(FileSystem.AppDataDirectory, "discovery"),
                    new(BuildSetting("DiscoveryMyanmarPlaylistId") ?? defaults.Myanmar,
                        BuildSetting("DiscoveryGlobalPlaylistId") ?? defaults.Global,
                        weekly ?? defaults.Weekly, RequireWeeklyDate: weekly is not null),
                    (id, token) => Services.PlaylistReader.ReadAsync(youtube, http, id, token, maxTracks: 50),
                    () => Connectivity.Current.NetworkAccess == NetworkAccess.Internet, TimeProvider.System);
            });
            builder.Services.AddSingleton<Services.SharingService>(sp =>
                new Services.RemoteSharingService(sp.GetRequiredKeyedService<HttpClient>("sharing"),
                    authServer, SharingUri("SharingWorkerUrl")));
            builder.Services.AddKeyedSingleton<HttpClient>("sharing", (_, _) =>
                new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) });
            // Keep cancellable lyrics traffic off AndroidMessageHandler's native
            // disconnect path. This client is independent of YouTube and artwork.
            builder.Services.AddKeyedSingleton<HttpClient>("lyrics", (_, _) =>
                new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(10) }));
            builder.Services.AddSingleton(sp => new Services.LrclibClient(sp.GetRequiredKeyedService<HttpClient>("lyrics"),
                $"NarHtaungLite/{AppInfo.Current.VersionString} (https://github.com/ZyH12356d/Nar-Htaung-Lite)"));
            builder.Services.AddSingleton(_ => new Services.LyricsCache(FileSystem.AppDataDirectory));
            builder.Services.AddSingleton(sp => new Services.LyricsService(sp.GetRequiredService<Services.LrclibClient>(),
                sp.GetRequiredService<Services.LyricsCache>(), async (song, token) =>
                {
                    var video = await sp.GetRequiredService<YoutubeExplode.YoutubeClient>().Videos.GetAsync(song.VideoId, token);
                    return new Models.LyricsSource(video.Title, video.Author.ChannelTitle, video.Description);
                }));
            
#if ANDROID
            builder.Services.AddSingleton<Services.ILocalAudioSource, Platforms.Android.AndroidLocalAudioSource>();
            builder.Services.AddSingleton<Services.IPlaybackFocus, Platforms.Android.AndroidPlaybackFocus>();
            builder.Services.AddSingleton<MusicPlayer.Services.IMediaNotificationService, MusicPlayer.Platforms.Android.MediaNotificationService>();
            builder.Services.AddSingleton<MusicPlayer.Services.IDownloadNotificationService, MusicPlayer.Platforms.Android.DownloadNotificationService>();
#elif WINDOWS
            builder.Services.AddSingleton<Services.ILocalAudioSource, Services.UnsupportedLocalAudioSource>();
            builder.Services.AddSingleton<Services.IPlaybackFocus, Platforms.Windows.WindowsPlaybackFocus>();
            builder.Services.AddSingleton<Services.IMediaNotificationService>(sp =>
                new Platforms.Windows.WindowsMediaNotificationService(() => sp.GetRequiredService<Services.PlayerService>()));
            builder.Services.AddSingleton<Services.IDownloadNotificationService, Services.StubDownloadNotificationService>();
#else
            builder.Services.AddSingleton<Services.ILocalAudioSource, Services.UnsupportedLocalAudioSource>();
            builder.Services.AddSingleton<MusicPlayer.Services.IMediaNotificationService, MusicPlayer.Services.StubMediaNotificationService>();
            builder.Services.AddSingleton<MusicPlayer.Services.IDownloadNotificationService, MusicPlayer.Services.StubDownloadNotificationService>();
#endif

            builder.Services.AddSingleton<App>();
            builder.Services.AddSingleton<MainPage>();
            builder.Services.AddSingleton(Plugin.Maui.Audio.AudioManager.Current);

            return builder.Build();
        }

        private static string? BuildSetting(string key) => typeof(MauiProgram).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(attribute => attribute.Key == key)?.Value;

        private static Uri? SharingUri(string key) =>
            Uri.TryCreate(BuildSetting(key), UriKind.Absolute, out var uri)
                && uri.Scheme is "http" or "https" ? uri : null;
    }
}
