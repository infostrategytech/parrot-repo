namespace Parrot.Mobile.Components.Features.Catalog;

/// <summary>
/// Picks a price list file (an Excel .xlsx or a CSV) for the import page, read on the phone with the web's
/// PriceListParser. Not the Inbox's file picker: that one only takes what can be sent in a chat, and a CSV can't.
/// </summary>
public interface IPriceSheetPicker
{
    /// <summary>False in the browser preview, where the page opens the browser's own file chooser instead.</summary>
    bool Native { get; }

    /// <summary>The chosen file's name and bytes; null when nothing was chosen.</summary>
    Task<PickedSheet?> PickAsync(CancellationToken token);
}

public sealed record PickedSheet(string Name, byte[] Content);

/// <summary>The browser preview's stand-in: the page's own file input does the picking.</summary>
public sealed class BrowserPriceSheetPicker : IPriceSheetPicker
{
    public bool Native => false;
    public Task<PickedSheet?> PickAsync(CancellationToken token) => Task.FromResult<PickedSheet?>(null);
}
