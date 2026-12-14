using Parrot.Application.Contracts.CalendarEvents;

namespace Parrot.Application.Contracts.Tools;

/// <summary>Whether the workspace's Cal.com can be used now, and the services (event types) the owner chose that
/// customers can book. Hidden event types are left out, as for Calendly.</summary>
public sealed record CalComStatusResponse(CalendarStatus Status, IReadOnlyList<CalComServiceItem> Services);

/// <summary>A Cal.com service an agent can offer. Id is Cal.com's event type id; BookingUrl is its public page.</summary>
public sealed record CalComServiceItem(string Id, string Name, int DurationMinutes, string BookingUrl);
