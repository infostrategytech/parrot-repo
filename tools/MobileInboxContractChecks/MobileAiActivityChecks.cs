using System.Net;
using System.Text;
using Parrot.Mobile.AppHost;

static class MobileAiActivityChecks
{
    public static async Task RunAsync()
    {
        const string access = "/api/workspaces/current/access";
        const string today = "/api/ai-operations/today";
        const string week = "/api/ai-operations/week";
        const string owner = """{"workspaceId":"test-workspace","role":"Owner","isCustomRole":false}""";
        var transport = new Transport();
        using var http = new HttpClient(transport) { BaseAddress = new("https://test.invalid") };
        var session = new MobileApiSession(http);
        var reader = new ApiMobileAiActivity(session);
        var ct = CancellationToken.None;
        await session.KeepAsync(new() { Token = "original", WorkspaceId = "test-workspace" });

        transport.Respond = path => path switch
        {
            access => Json(owner),
            today => Json("""{"conversations":8,"answeredAlone":6,"passedToTeam":2,"tasksCreated":1,"teamReplyMinutes":5}"""),
            week => Json("[1,2,0,4,5,6,8]"),
            _ => throw new Exception($"Unexpected activity route: {path}"),
        };
        var result = await reader.ReadAsync(ct);
        Check(result.Today is { Conversations: 8, AnsweredShare: 75, PassedToTeam: 2, TasksCreated: 1, TeamReplyMinutes: 5 } &&
              result.Week!.SequenceEqual([1, 2, 0, 4, 5, 6, 8]) && result.WeekEndingOn == new DateOnly(2026, 12, 3),
            "Expected web activity totals and seven UTC-labelled days in their original order.");
        Check(transport.Paths.SequenceEqual([access, today, week]), "The workspace access check must come first and the counts must be unfiltered.");

        transport.Paths.Clear();
        result = await reader.ReadTodayAsync(ct);
        Check(result.Today is { Conversations: 8 } && result.Week is null &&
              transport.Paths.SequenceEqual([access, today]), "The Agents list should not request a seven-day chart.");

        transport.Reset(path => path switch
        {
            access => Json(owner),
            today => Json("""{"conversations":0,"answeredAlone":0,"passedToTeam":0,"tasksCreated":0}"""),
            _ => new(HttpStatusCode.ServiceUnavailable),
        });
        result = await reader.ReadAsync(ct);
        Check(result.Today is { Conversations: 0 } && result.Week is null, "A genuine quiet day must not be confused with a failed week.");

        transport.Reset(path => path switch
        {
            access => Json(owner),
            today => Json("""{"conversations":0,"answeredAlone":0,"passedToTeam":0}"""),
            _ => Json("[0,0,0,0,0,0,0]"),
        });
        result = await reader.ReadAsync(ct);
        Check(result.Today is null && result.Week is { Count: 7 }, "An omitted counter must not become a fake zero.");
        transport.Reset(path => path == access ? Json(owner) : Json("[0,0,0,0,0,0,null]"));
        result = await reader.ReadAsync(ct);
        Check(result.Week is null && result.Today is null, "A malformed summary must not be displayed.");

        transport.Reset(_ => Json("""{"workspaceId":"test-workspace","role":"Owner","isCustomRole":true}"""));
        result = await reader.ReadAsync(ct);
        Check(result.OwnerOnly && transport.Paths.SequenceEqual([access]), "A custom role must not read workspace-wide numbers.");
        transport.Reset(_ => Json(owner.Replace("test-workspace", "other-workspace", StringComparison.Ordinal)));
        result = await reader.ReadAsync(ct);
        Check(result.Today is null && transport.Paths.SequenceEqual([access]), "Access for a different workspace must not be trusted.");
        transport.Reset(_ => new(HttpStatusCode.Forbidden));
        result = await reader.ReadAsync(ct);
        Check(result.OwnerOnly && transport.Paths.SequenceEqual([access]), "Forbidden access must not request analytics.");

        transport.Reset(path =>
        {
            if (path == access) return Json(owner);
            // KeepAsync updates Current before it persists. The old 401 must not expire the new login.
            _ = session.KeepAsync(new() { Token = "new", WorkspaceId = "other-workspace" });
            return new(HttpStatusCode.Unauthorized);
        });
        var refused = false;
        session.Refused += () => refused = true;
        try
        {
            await reader.ReadAsync(ct);
            throw new Exception("Activity from a previous session was not discarded.");
        }
        catch (OperationCanceledException) { }
        Check(!refused && !transport.Paths.Contains(week), "A workspace change must not send an additional request or apply an old 401.");
        Console.WriteLine("Mobile AI activity: owner access, workspace isolation, counts and partial failures verified.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
        Headers = { Date = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero) },
    };

    private sealed class Transport : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public Func<string, HttpResponseMessage> Respond { get; set; } = _ => throw new InvalidOperationException();

        public void Reset(Func<string, HttpResponseMessage> respond)
        {
            Paths.Clear();
            Respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.Query.Length == 0 &&
                  request.Headers.Authorization?.Parameter == "original", "Expected a read-only request bound to the original workspace.");
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            return Task.FromResult(Respond(path));
        }
    }
}
