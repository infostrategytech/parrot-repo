namespace Parrot.Mobile.Components.Features.Customers;

/// <summary>One person in the phone's contacts: their name, and the numbers and emails saved for them.</summary>
public sealed record PhoneContact(string Id, string Name, IReadOnlyList<string> Phones, IReadOnlyList<string> Emails);

public enum PhoneContactsAccess { Allowed, Denied, Unavailable }

public sealed record PhoneContactsResult(PhoneContactsAccess Access, IReadOnlyList<PhoneContact> Contacts);

/// <summary>
/// The phone's own contacts, read on the phone once the person allows it, so they can choose who to import (designer,
/// 23 November 2026). Nothing is sent anywhere: only the contacts chosen and then added reach the customers API.
/// </summary>
public interface IPhoneContacts
{
    /// <summary>False where there's no address book to read (the import then offers a contacts file instead).</summary>
    bool Available { get; }
    /// <summary>Asks for access if it hasn't been given, then reads the contacts that have a number or an email.</summary>
    Task<PhoneContactsResult> ReadAsync(CancellationToken token);
    /// <summary>The app's page in the phone's settings, to allow access after saying no.</summary>
    Task OpenSettingsAsync();
}

/// <summary>
/// Picks a customer list file: a spreadsheet (Excel or CSV) or a contacts file (.vcf), read on the phone with the web's
/// CustomerImport. Not the Inbox's or the price list's picker: neither takes a contacts file.
/// </summary>
public interface ICustomerFilePicker
{
    /// <summary>False in the browser preview, where the page opens the browser's own file chooser instead.</summary>
    bool Native { get; }
    /// <summary>The chosen file's name and bytes; null when nothing was chosen.</summary>
    Task<PickedCustomerFile?> PickAsync(CancellationToken token);
}

public sealed record PickedCustomerFile(string Name, byte[] Content);

/// <summary>The browser preview's stand-in: the page's own file input does the picking.</summary>
public sealed class BrowserCustomerFilePicker : ICustomerFilePicker
{
    public bool Native => false;
    public Task<PickedCustomerFile?> PickAsync(CancellationToken token) => Task.FromResult<PickedCustomerFile?>(null);
}

/// <summary>
/// The browser preview has no address book: a few sample contacts, as a phone would give them (several numbers, a
/// contact with only an email, one with neither), so the chooser can be designed there. Never registered on a phone.
/// </summary>
public sealed class PreviewPhoneContacts : IPhoneContacts
{
    public bool Available => true;
    public async Task<PhoneContactsResult> ReadAsync(CancellationToken token)
    {
        await Task.Delay(500, token);
        return new(PhoneContactsAccess.Allowed, [
            new("p1", "Aunty Bimpe (fabric)", ["0803 123 4567"], []),
            new("p2", "Chinedu Tailor", ["+234 806 555 0192", "0703 555 0192"], []),
            new("p3", "Damola", ["0812 987 6543"], ["damola@example.com"]),
            new("p4", "Esther Lagos Island", ["0909 222 3344"], []),
            new("p5", "Funmi Aso-ebi", ["0805 444 1199"], []),
            new("p6", "Gbenga Delivery", ["0816 000 7788"], []),
            new("p7", "Ijeoma (Ikeja shop)", [], ["ijeoma.shop@example.com"]),
            new("p8", "Kemi's Kitchen", ["0803 555 1017"], []),
            new("p9", "Mama Tobi", ["0708 112 2334"], []),
            new("p10", "Ngozi Bridal", ["0817 300 4500"], ["ngozi.bridal@example.com"]),
        ]);
    }
    public Task OpenSettingsAsync() => Task.CompletedTask;
}
