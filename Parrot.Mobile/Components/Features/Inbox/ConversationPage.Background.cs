using Microsoft.JSInterop;

namespace Parrot.Mobile.Components.Features.Inbox;

/// <summary>
/// The chat's options from the ⋯ in its header (designer, 9 December 2026, as the web's More actions): the chat's
/// background, kept on this phone (mobile-host.js) and drawn by the shared chat-backgrounds.css.
/// </summary>
public partial class ConversationPage
{
    private bool _optionsOpen;
    private string _background = "mist";

    private async Task OpenOptionsAsync()
    {
        _optionsOpen = true;
        try
        {
            await using var host = await JS.InvokeAsync<IJSObjectReference>("import", "./mobile-host.js");
            _background = await host.InvokeAsync<string>("chatBackground");
        }
        catch (JSException) { }
        catch (JSDisconnectedException) { }
    }

    private async Task ChooseBackgroundAsync(string value)
    {
        _background = value;
        _optionsOpen = false;
        try
        {
            await using var host = await JS.InvokeAsync<IJSObjectReference>("import", "./mobile-host.js");
            await host.InvokeVoidAsync("setChatBackground", value);
        }
        catch (JSException) { }
        catch (JSDisconnectedException) { }
    }
}
