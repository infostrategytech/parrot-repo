namespace Parrot.Application.Tools;

/// <summary>A tool the server knows: its id, whose sign-in it uses (named in messages), and its action ids.</summary>
public sealed record ToolDefinition(string Id, string Provider, IReadOnlyList<string> Actions);

/// <summary>
/// The tools the server can hold connections for. The web app lists more (Accelerate, Google Sheets);
/// each is added here when its connection is built, so the server never accepts access to a tool it can't run.
/// </summary>
public static class ToolCatalog
{
    public const string GoogleCalendar = "google-calendar";
    public const string Calendly = "calendly";
    public const string CalCom = "cal-com";

    /// <summary>The tools an agent books appointments through. An agent uses one of them at a time.</summary>
    public static IReadOnlyList<string> Scheduling { get; } = [GoogleCalendar, Calendly, CalCom];

    public static IReadOnlyList<ToolDefinition> All { get; } =
    [
        new (GoogleCalendar, "Google", ["create-events"]),
        new (Calendly, "Calendly", ["check-availability", "create-bookings"]),
        new (CalCom, "Cal.com", ["check-availability", "create-bookings"]),
    ];

    public static ToolDefinition? Find(string toolId) => All.FirstOrDefault(tool => tool.Id == toolId);

    /// <summary>The tool as people call it, with the account it's connected to: "Google Calendar (ada@shop.ng)".</summary>
    public static string DisplayName(string toolId, string? account)
    {
        string name = toolId switch
        {
            GoogleCalendar => "Google Calendar",
            Calendly => "Calendly",
            CalCom => "Cal.com",
            _ => toolId,
        };
        return string.IsNullOrWhiteSpace(account) ? name : $"{name} ({account})";
    }
}
