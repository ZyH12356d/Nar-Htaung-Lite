namespace MusicPlayer
{
    public partial class App : Application
    {
        private readonly MainPage _mainPage;

        private readonly Services.PlayerService _player;

        public App(MainPage mainPage, Services.PlayerService player)
        {
            InitializeComponent();
            _mainPage = mainPage;
            _player = player;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(_mainPage) { Title = "Nar Htaung Lite" };
            window.Stopped += (_, _) => _player.SavePlaybackPosition();
            return window;
        }
    }
}
