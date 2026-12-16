using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Parrot.Mobile.AppHost;

namespace Parrot.Mobile
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            // Razor uses the shared Geist assets, not template OpenSans.
            builder.UseMauiApp<App>();

            // The real app, on the web's backend.
            builder.Services.AddMobileFrontend();
            builder.Services.AddMobileLiveBackend();

#if DEBUG
    		builder.Services.AddBlazorWebViewDeveloperTools();
    		builder.Logging.AddDebug();
#endif

            var app = builder.Build();
            // The API learns where this phone's push goes once someone is signed in.
            app.Services.GetService<MobilePushRegistration>()?.Start();
            return app;
        }
    }
}
