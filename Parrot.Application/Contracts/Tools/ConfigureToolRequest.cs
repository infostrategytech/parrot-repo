namespace Parrot.Application.Contracts.Tools;

/// <summary>Finish connecting. ExpectedRevision: the connection's revision the window read; a change made meanwhile is refused.
/// Google Calendar has nothing to choose: events go to the main calendar.</summary>
public sealed record ConfigureToolRequest(int ExpectedRevision);
