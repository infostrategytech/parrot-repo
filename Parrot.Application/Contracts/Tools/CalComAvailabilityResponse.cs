namespace Parrot.Application.Contracts.Tools;

/// <summary>Whether a Cal.com service can be booked at the time asked, and the next times it can (UTC).</summary>
public sealed record CalComAvailabilityResponse(bool Available, IReadOnlyList<DateTime> OtherStarts);
