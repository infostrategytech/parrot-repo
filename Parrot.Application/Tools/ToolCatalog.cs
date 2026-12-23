using Parrot.Domain.Entities;

namespace Parrot.Application.Tools;

/// <summary>What a tool is for. An agent holds one tool of a kind that's one per agent (see AgentBookingTool).</summary>
public enum ToolKind
{
    /// <summary>Books appointments: one per agent (owner, 14 December 2026).</summary>
    Bookings,
}

/// <summary>A tool the server knows: its id, whose sign-in it uses (named in messages), its action ids and its kind.</summary>
public sealed record ToolDefinition(string Id, string Provider, IReadOnlyList<string> Actions, ToolKind Kind);

/// <summary>
/// The tools the server can hold connections for. The web app lists more (Accelerate, Google Sheets);
/// each is added here when its connection is built, so the server never accepts access to a tool it can't run.
/// </summary>
public static class ToolCatalog
{
    public const string GoogleCalendar = "google-calendar";
    public const string Calendly = "calendly";
    public const string CalCom = "cal-com";

    // The kinds an agent holds only one tool of. The web app's catalog says the same (a test keeps them in step).
    private static readonly ToolKind[] OnePerAgentKinds = [ToolKind.Bookings];

    public static IReadOnlyList<ToolDefinition> All { get; } =
    [
        new (GoogleCalendar, "Google", ["create-events"], ToolKind.Bookings),
        new (Calendly, "Calendly", ["check-availability", "create-bookings"], ToolKind.Bookings),
        new (CalCom, "Cal.com", ["check-availability", "create-bookings"], ToolKind.Bookings),
    ];

    /// <summary>The tools an agent books appointments through. An agent uses one of them at a time.</summary>
    public static IReadOnlyList<string> Scheduling { get; } = [.. All.Where(tool => tool.Kind == ToolKind.Bookings).Select(tool => tool.Id)];

    public static ToolDefinition? Find(string toolId) => All.FirstOrDefault(tool => tool.Id == toolId);

    /// <summary>The one specialist the AI service gives an agent for every booking tool (Omni, 23 December 2026). It
    /// doesn't know which tool the agent books through; Parrot does, and routes each booking call to it.</summary>
    public const string BookingsSpecialist = "bookings";

    /// <summary>The specialist the AI service knows a tool by: bookings for any booking tool, else the tool itself.</summary>
    public static string SpecialistFor(string toolId) => Find(toolId)?.Kind == ToolKind.Bookings ? BookingsSpecialist : toolId;

    /// <summary>Whether an agent holds only one tool of this one's kind.</summary>
    public static bool IsOnePerAgent(string toolId) => Find(toolId) is { } tool && OnePerAgentKinds.Contains(tool.Kind);

    /// <summary>
    /// The booking tool an agent books through: the one Parrot keeps for it (<paramref name="chosenToolId"/>) while it
    /// is still connected, otherwise the workspace's only booking tool. With several and no choice of its own, none:
    /// picking one would be a guess. A tool that needs reconnecting still counts, so the agent can say so.
    /// </summary>
    public static ToolConnection? BookingToolFor(string? chosenToolId, IEnumerable<ToolConnection> connections)
    {
        List<ToolConnection> usable = [.. connections.Where(c => Find(c.ToolId)?.Kind == ToolKind.Bookings
            && c.Status is ToolConnectionStatus.Connected or ToolConnectionStatus.NeedsAttention)];
        return usable.FirstOrDefault(c => c.ToolId == chosenToolId) ?? (usable.Count == 1 ? usable[0] : null);
    }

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
