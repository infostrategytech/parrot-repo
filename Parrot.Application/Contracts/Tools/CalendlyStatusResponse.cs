namespace Parrot.Application.Contracts.Tools;

/// <summary>Whether Calendly is connected for this workspace and which event types are available for booking.</summary>
public sealed record CalendlyStatusResponse(
    bool Connected,
    bool BooksInChat,
    IReadOnlyList<CalendlyEventTypeItem> EventTypes);

public sealed record CalendlyEventTypeItem(
    string Uri,
    string Name,
    int DurationMinutes,
    string SchedulingUrl,
    bool Hidden,
    bool Paid);
