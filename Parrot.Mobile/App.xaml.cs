namespace Parrot.Mobile
{
    public partial class App : Application
    {
        private readonly AppHost.MobileHostState _host;
        public App(AppHost.MobileHostState host)
        {
            InitializeComponent();
            _host = host;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            var window = new Window(new MainPage(_host)) { Title = AppHost.MobileBrand.Name };
            window.Stopped += (_, _) => _host.Suspend();
#if !ANDROID
            // Whether yára is on screen (Android counts its own screens in MainActivity, since a relaunch can stop an
            // older one after the new one is showing).
            window.Stopped += (_, _) => _host.SetForeground(false);
            window.Activated += (_, _) => _host.SetForeground(true);
            window.Resumed += (_, _) => _host.SetForeground(true);
#endif
            return window;
        }
    }
}
