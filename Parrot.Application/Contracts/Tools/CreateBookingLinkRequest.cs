namespace Parrot.Application.Contracts.Tools;

/// <summary>Request a one-time booking link for a specific Calendly event type.</summary>
public sealed record CreateBookingLinkRequest(string EventTypeUri);
