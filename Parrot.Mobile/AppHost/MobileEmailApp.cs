namespace Parrot.Mobile.AppHost;

/// <summary>
/// Opens the phone's own email app at its inbox (not a new message), so the code can be read without losing the
/// screen it goes into. Nothing is read from the email app.
/// </summary>
public interface IMobileEmailApp
{
    Task OpenAsync();
}

/// <summary>The browser preview: there is no email app to open.</summary>
public sealed class PreviewMobileEmailApp : IMobileEmailApp
{
    public Task OpenAsync() => Task.CompletedTask;
}
