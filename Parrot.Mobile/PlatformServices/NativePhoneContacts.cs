using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.Communication;
using Parrot.Mobile.Components.Features.Customers;

namespace Parrot.Mobile.PlatformServices;

/// <summary>
/// The phone's address book, read on the phone after the person allows it (Android: READ_CONTACTS; iPhone:
/// NSContactsUsageDescription). Only names, numbers and emails are read, and nothing leaves the phone until the
/// person chooses contacts and adds them as customers.
/// </summary>
public sealed class NativePhoneContacts : IPhoneContacts
{
    public bool Available => DeviceInfo.Current.Platform == DevicePlatform.Android || DeviceInfo.Current.Platform == DevicePlatform.iOS;

    public async Task<PhoneContactsResult> ReadAsync(CancellationToken token)
    {
        if (!Available) return new(PhoneContactsAccess.Unavailable, []);
        var status = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var current = await Permissions.CheckStatusAsync<Permissions.ContactsRead>();
            return current == PermissionStatus.Granted ? current : await Permissions.RequestAsync<Permissions.ContactsRead>();
        });
        if (status != PermissionStatus.Granted) return new(PhoneContactsAccess.Denied, []);
        token.ThrowIfCancellationRequested();
        var contacts = await Task.Run(async () => (await Contacts.Default.GetAllAsync(token)).ToList(), token);
        var people = contacts
            .Select(contact => new PhoneContact(contact.Id ?? Guid.NewGuid().ToString("N"), Name(contact),
                contact.Phones.Select(phone => phone.PhoneNumber?.Trim() ?? "").Where(number => number.Length > 0).Distinct().ToArray(),
                contact.Emails.Select(email => email.EmailAddress?.Trim() ?? "").Where(email => email.Length > 0).Distinct().ToArray()))
            .Where(person => person.Phones.Count > 0 || person.Emails.Count > 0)
            .OrderBy(person => person.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        return new(PhoneContactsAccess.Allowed, people);
    }

    public Task OpenSettingsAsync() => MainThread.InvokeOnMainThreadAsync(AppInfo.Current.ShowSettingsUI);

    private static string Name(Contact contact)
    {
        if (!string.IsNullOrWhiteSpace(contact.DisplayName)) return contact.DisplayName.Trim();
        return string.Join(" ", new[] { contact.GivenName, contact.FamilyName }.Where(part => !string.IsNullOrWhiteSpace(part))).Trim();
    }
}
