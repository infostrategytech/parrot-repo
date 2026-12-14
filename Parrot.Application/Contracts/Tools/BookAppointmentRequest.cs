namespace Parrot.Application.Contracts.Tools;

/// <summary>
/// An agent books a time for the customer in a conversation. RequestId makes a retry return the same appointment.
/// DurationMinutes is for tools that don't know the length (Google Calendar). Tools that book services (Cal.com) need
/// OptionId, the customer's name and an email or a phone number (international format, such as +2348012345678), and
/// may send them the confirmation; TimeZone is the customer's (IANA), or the account's when left out.
/// </summary>
public sealed record BookAppointmentRequest(
    Guid RequestId,
    string? Title,
    DateTime StartsAt,
    int DurationMinutes = 60,
    string? Notes = null,
    string? OptionId = null,
    string? CustomerName = null,
    string? CustomerEmail = null,
    string? CustomerPhone = null,
    string? TimeZone = null);
