namespace Parrot.Application.Contracts.Tools;

/// <summary>An agent books a Cal.com service for the customer. Cal.com needs the customer's name and an email or a
/// phone number (international format, such as +2348012345678); it may send them the confirmation. TimeZone is the
/// customer's (IANA); when left out the account's is used. RequestId makes a retry return the same booking.</summary>
public sealed record CreateCalComBookingRequest(
    Guid RequestId,
    string? OptionId,
    string? Title,
    DateTime StartsAt,
    string? CustomerName,
    string? CustomerEmail,
    string? CustomerPhone,
    string? TimeZone,
    string? Notes);
