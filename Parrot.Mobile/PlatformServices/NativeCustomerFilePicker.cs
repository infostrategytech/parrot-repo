using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Storage;
using Parrot.Mobile.Components.Features.Customers;
using Parrot.Web.Features.Dashboard.Customers;

namespace Parrot.Mobile.PlatformServices;

/// <summary>The phone's own file chooser, limited to customer lists: Excel, CSV and contacts files. Only the chosen file is read.</summary>
public sealed class NativeCustomerFilePicker : ICustomerFilePicker
{
    private static readonly FilePickerFileType Lists = new(new Dictionary<DevicePlatform, IEnumerable<string>>
    {
        [DevicePlatform.Android] = ["text/csv", "text/comma-separated-values", "application/csv", "text/plain",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "text/vcard", "text/x-vcard", "text/directory"],
        [DevicePlatform.iOS] = ["public.comma-separated-values-text", "public.plain-text", "org.openxmlformats.spreadsheetml.sheet", "public.vcard"],
    });

    public bool Native => true;

    public async Task<PickedCustomerFile?> PickAsync(CancellationToken token)
    {
        var chosen = await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose your customer list", FileTypes = Lists }));
        token.ThrowIfCancellationRequested();
        if (chosen is null) return null;
        // The web's limits: a contacts file can be the largest, a spreadsheet or a text list less.
        var extension = Path.GetExtension(chosen.FileName).ToLowerInvariant();
        var limit = extension == ".vcf" ? CustomerImport.MaxVcfBytes : extension == ".xlsx" ? CustomerImport.MaxSheetBytes : CustomerImport.MaxTextBytes;
        await using var stream = await chosen.OpenReadAsync();
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) > 0)
        {
            if (memory.Length + read > limit) throw new InvalidDataException($"That file is bigger than {limit / (1024 * 1024)} MB. Split it and import it in parts.");
            memory.Write(buffer, 0, read);
        }
        return new PickedCustomerFile(chosen.FileName, memory.ToArray());
    }
}
