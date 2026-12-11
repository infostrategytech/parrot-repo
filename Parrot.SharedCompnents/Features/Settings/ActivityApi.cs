using System.Globalization;

namespace Parrot.Web.Features.Settings;

/// <summary>
/// The activity log as the API serves it (GET api/activity): the request for a query, and the answer as the page
/// reads it. The web and the phone app ask and read it the same way.
/// </summary>
public static class ActivityApi
{
    public const int MaxPageSize = 200;

    /// <summary>The API's answer as the page reads it (the phone app reads the same).</summary>
    public static ActivityPage ToPage(Page page) =>
        new(page.Items.Select(ToEvent).ToList(), page.Total, page.Actors.Select(ToActor).ToList());

    /// <summary>GET api/activity for a query (the phone app asks the same).</summary>
    public static string Path(ActivityQuery query, int offset, int limit)
    {
        List<string> parts = [$"offset={offset}", $"limit={Math.Clamp(limit, 1, MaxPageSize)}"];
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        if (query.ActorId is { } actor) parts.Add("actorId=" + Uri.EscapeDataString(actor));
        if (query.Area is { } area && ActivityWords.AreaKey(area) is { } key) parts.Add("area=" + key);
        if (query.Days is { } days) parts.Add("days=" + days.ToString(CultureInfo.InvariantCulture));
        return "api/activity?" + string.Join("&", parts);
    }

    private static ActivityEvent ToEvent(Event e) => new(
        e.Id.ToString("N"),
        DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc),
        ToActor(e.Actor),
        e.Action,
        e.Subject,
        e.Detail,
        e.Changes?.Select(c => new ActivityChange(c.Field, c.From, c.To)).ToList(),
        e.Link,
        e.Device,
        Location: null,
        Client: e.Client);

    private static ActivityActor ToActor(Actor a) => new(
        a.Kind switch { "agent" => ActorKind.Agent, "system" => ActorKind.System, _ => ActorKind.Person },
        a.Id,
        a.Name,
        a.Role);

    public sealed record Page(List<Event> Items, int Total, List<Actor> Actors);

    public sealed record Event(Guid Id, DateTime OccurredAt, Actor Actor, string Action, string? Subject, string? Detail,
        List<Change>? Changes, string? Link, string? WorkspaceId, string? Client, string? Device);

    public sealed record Actor(string Kind, string Id, string Name, string? Role);

    public sealed record Change(string Field, string? From, string? To);
}
