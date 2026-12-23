using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Test.Parrot.Api.Tests.Services.Tools;

namespace Test.Parrot.Api.Tests.Mcp;

/// <summary>
/// The scheduling tools' contract with Omni, pinned exactly: the tool list (names, descriptions, arguments, hints) and
/// every answer and error, for each way a workspace can be set up. Refactoring how providers are wired must leave
/// these files unchanged; a deliberate change shows up as their diff (see ContractSnapshot).
/// </summary>
public sealed partial class SchedulingToolsMcpTests
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private static readonly string[] SchedulingToolNames =
    [
        "get_scheduling_status", "get_booking_options", "create_scheduling_link", "check_availability",
        "create_appointment", "cancel_appointment", "reschedule_appointment",
    ];

    private static readonly Guid FirstRequest = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SecondRequest = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid UnknownEvent = Guid.Parse("99999999-9999-9999-9999-999999999999");

    // A whole hour two days ahead: in the future and within two years whenever the tests run. Answers name it as
    // {start}, {start+1h} and so on, so the snapshots don't change with the date.
    private readonly long _start = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600 * 3600) + (2 * 86400);

    [Fact]
    public async Task Contract_tool_list()
    {
        await using McpClient client = await ConnectAsync(Workspace);

        IList<McpClientTool> tools = await client.ListToolsAsync();

        JsonArray list = [];
        foreach (McpClientTool tool in tools.Where(t => SchedulingToolNames.Contains(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            ToolAnnotations? hints = tool.ProtocolTool.Annotations;
            list.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["title"] = tool.ProtocolTool.Title,
                ["description"] = tool.Description,
                ["read_only"] = hints?.ReadOnlyHint,
                ["destructive"] = hints?.DestructiveHint,
                ["idempotent"] = hints?.IdempotentHint,
                ["open_world"] = hints?.OpenWorldHint,
                ["input_schema"] = JsonNode.Parse(tool.JsonSchema.GetRawText()),
            });
        }

        Assert.Equal(SchedulingToolNames.Length, list.Count);
        ContractSnapshot.Match("scheduling-tools.list.json", list.ToJsonString(Indented));
    }

    [Fact]
    public async Task Contract_with_no_scheduling_tool()
    {
        Transcript transcript = new(this);
        await using McpClient client = await ConnectAsync(Workspace);

        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "101"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start));
        await transcript.CallAsync(client, "create_appointment", Booking(FirstRequest));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", UnknownEvent));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", UnknownEvent), ("new_start_unix", _start));

        ContractSnapshot.Match("scheduling-tools.none.json", transcript.ToJson());
    }

    [Fact]
    public async Task Contract_with_google_calendar()
    {
        Transcript transcript = new(this);
        ToolConnection calendar = ConnectCalendar(Workspace);
        _calendar.BusyPeriods.Add((At(2 * 3600), At(3 * 3600)));
        await using McpClient client = await ConnectAsync(Workspace);

        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", CalendlyEventTypeUri));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start + (2 * 3600)), ("duration_minutes", 30));
        await transcript.CallAsync(client, "create_appointment", Booking(FirstRequest, ("notes", "First visit")));
        await transcript.CallAsync(client, "create_appointment", Booking(FirstRequest));
        await transcript.CallAsync(client, "create_appointment", Booking(SecondRequest, ("start_unix", _start + (2 * 3600))));
        await transcript.CallAsync(client, "create_appointment", Booking(SecondRequest, ("connection_id", UnknownEvent)));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + 86400), ("duration_minutes", 45));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + (2 * 3600)));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", FirstRequest));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", FirstRequest));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + 86400));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", UnknownEvent));

        calendar.SettingsJson = new GoogleCalendarConnectionSettings { AllowDoubleBooking = true }.ToJson();
        await transcript.CallAsync(client, "get_scheduling_status");
        calendar.Status = ToolConnectionStatus.NeedsAttention;
        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "create_appointment", Booking(SecondRequest));

        ContractSnapshot.Match("scheduling-tools.google-calendar.json", transcript.ToJson());
    }

    [Fact]
    public async Task Contract_with_calendly()
    {
        Transcript transcript = new(this);
        ToolConnection calendly = ConnectCalendly(Workspace);
        await using McpClient client = await ConnectAsync(Workspace);

        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", CalendlyEventTypeUri));
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "https://api.calendly.com/event_types/et2"));
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "https://api.calendly.com/event_types/unknown"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start));
        await transcript.CallAsync(client, "create_appointment", Booking(FirstRequest));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", UnknownEvent));

        _calendlyClient.SchedulingLinkSupported = false;
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", CalendlyEventTypeUri));
        calendly.Status = ToolConnectionStatus.NeedsAttention;
        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");

        ContractSnapshot.Match("scheduling-tools.calendly.json", transcript.ToJson());
    }

    [Fact]
    public async Task Contract_with_cal_com()
    {
        Transcript transcript = new(this);
        ToolConnection calCom = CalComBookingServiceTests.Connection(Workspace);
        _toolConnections.Connections.Add(calCom);
        _calCom.FreeStarts.AddRange([At(3600), At(2 * 3600), At(86400)]);
        await using McpClient client = await ConnectAsync(Workspace);

        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "101"));
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "102"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start), ("option_uri", "101"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start + 3600), ("option_uri", "101"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start));
        await transcript.CallAsync(client, "create_appointment", Booking(FirstRequest));
        await transcript.CallAsync(client, "create_appointment", CalComBooking(FirstRequest, ("customer_email", null), ("customer_phone", "08012345678")));
        await transcript.CallAsync(client, "create_appointment", CalComBooking(FirstRequest, ("notes", "First visit")));
        await transcript.CallAsync(client, "create_appointment", CalComBooking(FirstRequest));
        _calCom.BookingFails.Enqueue(CalComFailure.SlotTaken);
        await transcript.CallAsync(client, "create_appointment", CalComBooking(SecondRequest, ("start_unix", _start + 3600)));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + 86400));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", FirstRequest));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", FirstRequest));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + (2 * 86400)));

        calCom.Status = ToolConnectionStatus.NeedsAttention;
        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "create_appointment", CalComBooking(SecondRequest));

        ContractSnapshot.Match("scheduling-tools.cal-com.json", transcript.ToJson());
    }

    [Fact]
    public async Task Contract_with_several_tools_and_per_agent_choices()
    {
        Transcript transcript = new(this);
        ConnectCalendar(Workspace);
        ConnectCalendly(Workspace);
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        _bookingTools.Tools[(Workspace, "agent-google")] = ToolCatalog.GoogleCalendar;
        _bookingTools.Tools[(Workspace, "agent-calendly")] = ToolCatalog.Calendly;
        _bookingTools.Tools[(Workspace, "agent-cal")] = ToolCatalog.CalCom;

        foreach (string? agent in new[] { "agent-google", "agent-calendly", "agent-cal", "agent-without-tools", null })
        {
            await using McpClient client = await ConnectAsync(Workspace, agent);
            transcript.Note($"agent: {agent ?? "(none in token)"}");
            await transcript.CallAsync(client, "get_scheduling_status");
            await transcript.CallAsync(client, "get_booking_options");
        }

        ContractSnapshot.Match("scheduling-tools.several.json", transcript.ToJson());
    }

    [Fact]
    public async Task Contract_for_another_workspaces_token()
    {
        Transcript transcript = new(this);
        ConnectCalendar(Workspace);
        _toolConnections.Connections.Add(CalComBookingServiceTests.Connection(Workspace));
        await using (McpClient mine = await ConnectAsync(Workspace, "agent-cal"))
        {
            _bookingTools.Tools[(Workspace, "agent-cal")] = ToolCatalog.CalCom;
            await mine.CallToolAsync("create_appointment", ToArguments(CalComBooking(FirstRequest)));
        }

        await using McpClient client = await ConnectAsync(Other);
        await transcript.CallAsync(client, "get_scheduling_status");
        await transcript.CallAsync(client, "get_booking_options");
        await transcript.CallAsync(client, "create_scheduling_link", ("option_uri", "101"));
        await transcript.CallAsync(client, "check_availability", ("start_unix", _start));
        await transcript.CallAsync(client, "create_appointment", Booking(SecondRequest));
        await transcript.CallAsync(client, "cancel_appointment", ("event_id", FirstRequest));
        await transcript.CallAsync(client, "reschedule_appointment", ("event_id", FirstRequest), ("new_start_unix", _start + 86400));

        ContractSnapshot.Match("scheduling-tools.other-workspace.json", transcript.ToJson());
    }

    private DateTime At(long secondsAfterStart) => DateTime.UnixEpoch.AddSeconds(_start + secondsAfterStart);

    private (string, object?)[] Booking(Guid requestId, params (string Name, object? Value)[] changes) =>
        With(
            [("connection_id", _connection), ("sender", Customer), ("title", "Appointment with Amaka"), ("start_unix", _start), ("request_id", requestId.ToString())],
            changes);

    private (string, object?)[] CalComBooking(Guid requestId, params (string Name, object? Value)[] changes) =>
        With(
            [.. Booking(requestId), ("option_uri", "101"), ("customer_name", "Amaka Obi"), ("customer_email", "amaka@example.test")],
            changes);

    private static (string, object?)[] With((string Name, object? Value)[] arguments, (string Name, object? Value)[] changes)
    {
        List<(string Name, object? Value)> merged = [.. arguments.Where(a => changes.All(c => c.Name != a.Name))];
        merged.AddRange(changes.Where(c => c.Value is not null));
        return [.. merged];
    }

    private static Dictionary<string, object?> ToArguments((string Name, object? Value)[] arguments) =>
        arguments.ToDictionary(a => a.Name, a => a.Value);

    /// <summary>The calls made and what came back, with values that change between runs named instead of shown.</summary>
    private sealed class Transcript(SchedulingToolsMcpTests test)
    {
        private readonly JsonArray _steps = [];

        public void Note(string text) => _steps.Add(new JsonObject { ["note"] = text });

        public Task CallAsync(McpClient client, string tool, params (string Name, object? Value)[] arguments) =>
            CallAsync(client, tool, (IEnumerable<(string Name, object? Value)>)arguments);

        public string ToJson() => Named(_steps.ToJsonString(Indented));

        private async Task CallAsync(McpClient client, string tool, IEnumerable<(string Name, object? Value)> arguments)
        {
            (string Name, object? Value)[] sent = [.. arguments];
            CallToolResult result = await client.CallToolAsync(tool, ToArguments(sent));
            string text = Text(result);
            JsonObject sentJson = [];
            foreach ((string name, object? value) in sent.OrderBy(a => a.Name, StringComparer.Ordinal))
            {
                sentJson[name] = JsonValue.Create(value?.ToString());
            }

            _steps.Add(new JsonObject
            {
                ["call"] = tool,
                ["arguments"] = sentJson,
                ["is_error"] = result.IsError == true,
                ["answer"] = TryParse(text) ?? JsonValue.Create(text),
            });
        }

        private static JsonNode? TryParse(string text)
        {
            try
            {
                return JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private string Named(string json)
        {
            json = json.Replace(test._connection.ToString(), "{conversation}", StringComparison.Ordinal);

            // Longest offsets first, so {start+1d} isn't half-replaced by a shorter one.
            (long Offset, string Name)[] times =
            [
                (2 * 86400, "{start+2d}"), (86400 + 1800, "{start+1d+30m}"), (86400 + 2700, "{start+1d+45m}"), (86400 + 3600, "{start+1d+1h}"), (86400, "{start+1d}"),
                (3 * 3600, "{start+3h}"), ((2 * 3600) + 1800, "{start+2h+30m}"), (2 * 3600, "{start+2h}"), (3600 + 1800, "{start+1h+30m}"),
                (3600, "{start+1h}"), (1800, "{start+30m}"), (0, "{start}"),
            ];
            foreach ((long offset, string name) in times)
            {
                string value = (test._start + offset).ToString(CultureInfo.InvariantCulture);

                // A number on its own becomes a quoted name, so the file stays valid JSON; inside text, just the name.
                json = Regex.Replace(json, $@"(?<=[:\[,]\s*){value}(?=\s*[,\]\}}])", $"\"{name}\"");
                json = json.Replace(value, name, StringComparison.Ordinal);
            }

            return json;
        }
    }
}
