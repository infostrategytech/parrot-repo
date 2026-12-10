namespace Parrot.Application.Tools;

/// <summary>
/// What a Google grant lets Parrot do on the calendar, from the scopes Google lists for events.insert and events.list.
/// Availability is read from the events list, not freeBusy, which none of the scopes Parrot asks for allow.
/// </summary>
public static class GoogleCalendarScopes
{
    private const string Prefix = "https://www.googleapis.com/auth/";

    private static readonly HashSet<string> CreateEvents =
    [
        Prefix + "calendar",
        Prefix + "calendar.events",
        Prefix + "calendar.events.owned",
    ];

    private static readonly HashSet<string> ReadEvents =
    [
        Prefix + "calendar",
        Prefix + "calendar.readonly",
        Prefix + "calendar.events",
        Prefix + "calendar.events.readonly",
        Prefix + "calendar.events.owned",
        Prefix + "calendar.events.owned.readonly",
    ];

    public static bool CanCreateEvents(IEnumerable<string> scopes) => scopes.Any(CreateEvents.Contains);

    public static bool CanCheckAvailability(IEnumerable<string> scopes) => scopes.Any(ReadEvents.Contains);
}
