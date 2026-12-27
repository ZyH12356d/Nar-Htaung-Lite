namespace MusicPlayer
{
    public partial class MainPage : ContentPage
    {
        private readonly Services.NavigationService _navigationService;

        public MainPage(Services.NavigationService navigationService)
        {
            InitializeComponent();
            _navigationService = navigationService;
        }

        private void OnBlazorWebViewInitialized(object? sender, Microsoft.AspNetCore.Components.WebView.BlazorWebViewInitializedEventArgs e)
        {
#if ANDROID
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                e.WebView.ImportantForAutofill = global::Android.Views.ImportantForAutofill.Yes;

            e.WebView.SetBackgroundColor(global::Android.Graphics.Color.Rgb(16, 21, 20));
#endif
        }

        protected override bool OnBackButtonPressed()
        {
            _ = _navigationService.HandleBackAsync(() => MainThread.BeginInvokeOnMainThread(MinimizeApp));
            return true;
        }

        private void MinimizeApp()
        {
#if ANDROID
            Platform.CurrentActivity?.MoveTaskToBack(true);
#elif WINDOWS
            if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window window &&
                window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
                presenter.Minimize();
#else
            Application.Current?.Quit();
#endif
        }
    }
}
