namespace Parrot.Application.Contracts.Tools;

/// <summary>Is this time free? DurationMinutes: how long, for tools that don't know it (Google Calendar). OptionId:
/// the service, for tools that book services (Cal.com), whose length it sets.</summary>
public sealed record AvailabilityRequest(DateTime StartUtc, int DurationMinutes, string? OptionId);
