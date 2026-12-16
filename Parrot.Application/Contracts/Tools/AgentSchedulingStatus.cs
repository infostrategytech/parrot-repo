namespace Parrot.Application.Contracts.Tools;

/// <summary>
/// What an agent can do with its booking tool. BookingType: "direct" (the agent books a time) or "link" (the customer
/// picks one), when connected. OptionsRequired: direct booking is for one of the tool's services, chosen from its
/// booking options.
/// </summary>
public sealed record AgentSchedulingStatus(SchedulingStatus Status, string? BookingType, bool OptionsRequired);
