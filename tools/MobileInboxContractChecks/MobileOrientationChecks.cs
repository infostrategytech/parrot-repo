using System.Net;
using System.Text;
using System.Text.Json;
using Parrot.Mobile.AppHost;

// Telling an agent its job on the real app (designer, 6 December 2026): the AI service's orientation routes, as the web
// reads them, on the phone's sign-in.
static class MobileOrientationChecks
{
    public static async Task RunAsync()
    {
        Transport transport = new();
        using HttpClient omni = new(transport) { BaseAddress = new("https://omni.test/") };
        using HttpClient main = new(new Transport()) { BaseAddress = new("https://test.invalid/") };
        MobileApiSession session = new(main);
        await session.KeepAsync(new() { Token = "owner-token", WorkspaceId = "test-workspace" });
        ApiMobileOrientation orientation = new(session, omni, omni);
        CancellationToken ct = CancellationToken.None;

        // Progress, in the service's own names.
        transport.Respond = _ => Text("""{"percent":42,"ready":false,"required_count":7,"reviewed_count":3,"pending_review":["refunds"],"can_activate":false,"topics":[{"key":"refunds","label":"Refunds","required":true,"status":"pending_review"}]}""", "application/json");
        MobileOrientationProgress progress = await orientation.ProgressAsync("agt_kemi", ct);
        Check(progress is { Percent: 42, RequiredCount: 7, ReviewedCount: 3, CanActivate: false } && progress.Topics!.Single().Status == "pending_review",
            "Progress reads as the web reads it.");
        Check(transport.Last!.RequestUri!.AbsolutePath == "/api/v1/orientation/progress/agt_kemi/detail" &&
              transport.Last.Headers.Authorization?.Parameter == "owner-token", "Progress is asked for one agent, as the signed-in owner.");

        // Its answer, in pieces, joined as they come; the owner's words go as a form field.
        transport.Respond = _ => Text("Got it. What should I ", "text/plain");
        StringBuilder said = new();
        await foreach (string piece in orientation.SendAsync("agt_kemi", "Never give discounts.", ct)) said.Append(piece);
        Check(said.ToString() == "Got it. What should I ", "The answer streams back as text.");
        Check(transport.LastBody!.Contains("Never give discounts.") && transport.Last!.RequestUri!.AbsolutePath == "/api/v1/orientation/text/agt_kemi",
            "What they said goes to the agent's conversation.");
        await foreach (string _ in orientation.StartAsync("agt_kemi", ct)) { }
        Check(transport.LastBody!.Contains("trigger_user"), "With nothing said yet, the agent is asked to speak first.");

        // Its forms: only this agent's events, each with its id; keep-alives and others left out.
        transport.Respond = _ => Text(
            ": keep-alive\n\n" +
            "id: evt-1\nevent: orientation.form.agt_kemi\ndata: {\"review_id\":\"rv-1\",\"form\":\"{\\\"title\\\":\\\"Refunds\\\",\\\"questions\\\":[]}\"}\n\n" +
            "id: evt-2\nevent: orientation.form.agt_other\ndata: {\"review_id\":\"rv-2\",\"form\":\"{}\"}\n\n", "text/event-stream");
        List<MobileOrientationForm> forms = [];
        await foreach (MobileOrientationForm form in orientation.FormsAsync("agt_kemi", ct)) forms.Add(form);
        Check(forms.Count == 1 && forms[0] is { EventId: "evt-1", ReviewId: "rv-1" } && forms[0].Form.GetProperty("title").GetString() == "Refunds",
            "Only this agent's forms, with the id that acknowledges them.");

        // Approving: the answers go with the form's ids, in the service's names.
        transport.Respond = _ => Text("true", "application/json");
        await orientation.AnswerAsync("agt_kemi", forms[0], new Dictionary<string, object?> { ["policy"] = "Within 7 days" }, ct);
        using (JsonDocument body = JsonDocument.Parse(transport.LastBody!))
        {
            Check(body.RootElement.GetProperty("event_id").GetString() == "evt-1" && body.RootElement.GetProperty("review_id").GetString() == "rv-1" &&
                  body.RootElement.GetProperty("answer").GetString()!.Contains("Within 7 days"), "An approval names the form it answers.");
        }

        // Refused, with the service's words.
        transport.Respond = _ => new(HttpStatusCode.Conflict) { Content = new StringContent("""{"message":"Finish the review first."}""", Encoding.UTF8, "application/json") };
        try
        {
            await orientation.AnswerAsync("agt_kemi", forms[0], new Dictionary<string, object?>(), ct);
            throw new Exception("A refusal must not pass as approved.");
        }
        catch (MobileAgentSaveException ex) { Check(ex.Message == "Finish the review first." && ex.StatusCode == HttpStatusCode.Conflict, "The service's own reason is shown."); }
        Console.WriteLine("Mobile orientation: progress, streamed answers, forms, approvals and refusals passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static HttpResponseMessage Text(string body, string type) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) };

    private sealed class Transport : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new(HttpStatusCode.OK) { Content = new StringContent("{}") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Last = request;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return Respond(request);
        }
    }
}
