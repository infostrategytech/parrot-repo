using Foundation;

namespace Parrot.Mobile
{
    [Register("AppDelegate")]
    public class AppDelegate : MauiUIApplicationDelegate
    {
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

        // Continue with Google or Facebook: yara://auth back from the browser goes to the waiting sign-in.
        public override bool OpenUrl(UIKit.UIApplication application, NSUrl url, NSDictionary options) =>
            Microsoft.Maui.ApplicationModel.Platform.OpenUrl(application, url, options) || base.OpenUrl(application, url, options);
    }
}
