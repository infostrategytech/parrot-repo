using Android.App;
using Android.Content;
using Android.Content.PM;

namespace Parrot.Mobile;

/// <summary>
/// Continue with Google or Facebook: where the phone's browser comes back to the app (yara://auth) once the API has
/// finished the sign-in. MAUI's WebAuthenticator picks the address up here and hands it to the waiting sign-in.
/// </summary>
[Activity(NoHistory = true, LaunchMode = LaunchMode.SingleTop, Exported = true)]
[IntentFilter([Intent.ActionView], Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "yara", DataHost = "auth")]
public class SocialSignInCallbackActivity : WebAuthenticatorCallbackActivity
{
}
