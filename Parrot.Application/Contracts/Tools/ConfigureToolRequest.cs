namespace Parrot.Application.Contracts.Tools;

/// <summary>Finish connecting. ExpectedRevision: the connection's revision the window read; a change made meanwhile is refused.
/// Google Calendar has nothing to choose. Calendly: SelectedServiceUris lists the event type URIs the workspace chose to offer.</summary>
public sealed record ConfigureToolRequest(int ExpectedRevision, IReadOnlyList<string>? SelectedServiceUris = null);
