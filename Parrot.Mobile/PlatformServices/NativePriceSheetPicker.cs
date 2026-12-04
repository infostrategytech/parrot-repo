using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
using Parrot.Mobile.Components.Features.Catalog;

namespace Parrot.Mobile.PlatformServices;

/// <summary>The phone's own file chooser, limited to spreadsheets. Only the chosen file is read; nothing is uploaded.</summary>
public sealed class NativePriceSheetPicker : IPriceSheetPicker
{
    // The web's limit: a price list larger than this is more than its first sheet of items.
    private const long MaxBytes = 5 * 1024 * 1024;

    private static readonly FilePickerFileType Sheets = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.Android] = ["text/csv", "text/comma-separated-values", "application/csv", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "application/vnd.ms-excel"],
        [DevicePlatform.iOS] = ["public.comma-separated-values-text", "org.openxmlformats.spreadsheetml.sheet", "com.microsoft.excel.xls"],
    });

    public bool Native => true;

    public async Task<PickedSheet?> PickAsync(CancellationToken token)
    {
        var chosen = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose an Excel or CSV file", FileTypes = Sheets }));
        token.ThrowIfCancellationRequested();
        if (chosen is null) return null;
        await using var stream = await chosen.OpenReadAsync();
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > MaxBytes) throw new InvalidDataException("That file is over 5 MB. Keep only the sheet with your items, then try again.");
            memory.Write(buffer, 0, read);
        }
        return new PickedSheet(chosen.FileName, memory.ToArray());
    }
}
