namespace Parrot.Application.Contracts.Tools;

/// <summary>A booking link ready to send to a contact. IsOneTimeLink is true when the URL is a Calendly scheduling
/// link (expires after one use); false when it is the event type's permanent scheduling URL (plan limitation).</summary>
public sealed record BookingLinkResponse(string Url, string EventTypeName, bool IsOneTimeLink);
