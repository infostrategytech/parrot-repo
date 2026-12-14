namespace Parrot.Application.Contracts.Tools;

/// <summary>A service an agent can offer: Id is what the tool knows it by (a Calendly URI, a Cal.com event type id).</summary>
public sealed record BookingOption(string Id, string Name, int DurationMinutes);
