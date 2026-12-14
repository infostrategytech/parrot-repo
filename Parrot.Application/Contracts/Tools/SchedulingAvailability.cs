namespace Parrot.Application.Contracts.Tools;

/// <summary>Whether the time asked is free. Conflicts: what's already there (Google Calendar). OtherStarts: the next
/// times that can be booked (UTC), from tools that know them (Cal.com); null otherwise.</summary>
public sealed record SchedulingAvailability(bool Available, IReadOnlyList<BusyPeriod> Conflicts, IReadOnlyList<DateTime>? OtherStarts = null);

/// <summary>A time already taken, in UTC.</summary>
public sealed record BusyPeriod(DateTime StartsAt, DateTime EndsAt);
