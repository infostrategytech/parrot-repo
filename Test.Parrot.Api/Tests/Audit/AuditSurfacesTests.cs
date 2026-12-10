using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Parrot.Api.Controllers;
using Parrot.Api.Middleware;
using Parrot.Application.Audit;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Services.Auth;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// Around the log: signing devices out is logged (not signing out yourself), every request says which app it came
// from, and the web and the phone read the API the same way, in the same words, with a download a spreadsheet can't
// be tricked by.
public class AuditSurfacesTests
{
    // ---------------------------------------------------------------- Signing devices out

    [Fact]
    public async Task SigningOutAnotherDevice_OrAllOthers_IsLogged_SigningOutThisOne_OrNothing_IsNot()
    {
        FakeAuthSessionRepository repository = new();
        AuthSessions phone = AuthSessionFixture.Sessions(repository, client: new FakeClient("mobile", "Pixel 8"));
        AuthSessions laptop = AuthSessionFixture.Sessions(repository, client: new FakeClient("web", "Web browser"));
        (AuthSession here, _) = await laptop.StartAsync("ada", "ws-1");
        (AuthSession pixel, _) = await phone.StartAsync("ada", "ws-1");
        await phone.StartAsync("ada", "ws-1");
        RecordingAuditTrail audit = new();
        AuthController controller = Controller("ada", here.Id);

        await controller.RevokeSessionAsync(pixel.Id, laptop, audit);
        await controller.SignOutOthersAsync(laptop, audit);
        await controller.SignOutOthersAsync(laptop, audit);
        await controller.RevokeSessionAsync(here.Id, laptop, audit);

        Assert.Equal(
            [(AuditActions.DeviceSignedOut, "Pixel 8"), (AuditActions.DevicesSignedOut, "1 device")],
            audit.Entries.Select(e => (e.Action, e.Detail)));
        Assert.All(audit.Entries, e => Assert.Equal(("person", "ada"), (e.Kind, e.Actor)));
    }

    private static AuthController Controller(string userId, Guid session)
    {
        AuthController controller = new(Mock.Of<IAuthService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
        controller.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(AuthService.SessionClaim, session.ToString())], "test"));
        return controller;
    }

    // ---------------------------------------------------------------- Which app a request came from

    [Theory]
    [InlineData("web", "web")]
    [InlineData("mobile", "mobile")]
    [InlineData("Mobile", "unknown")]
    [InlineData("android; DROP TABLE", "unknown")]
    [InlineData(null, "unknown")]
    public void A_request_is_from_the_web_the_phone_app_or_unknown_and_nothing_else(string? header, string client)
    {
        DefaultHttpContext context = new();
        if (header is not null) context.Request.Headers["X-Yara-Client"] = header;

        Assert.Equal(client, RequestClients.Of(context));
    }

    // ---------------------------------------------------------------- The web and the phone read it alike

    [Fact]
    public void The_query_is_asked_as_the_api_reads_it()
    {
        Assert.Equal("api/activity?offset=0&limit=15", ActivityApi.Path(new ActivityQuery(), 0, 15));
        Assert.Equal("api/activity?offset=30&limit=200&search=ada%20%26%20co&actorId=system&area=catalog&days=7",
            ActivityApi.Path(new ActivityQuery(" ada & co ", "system", ActivityArea.Products, 7), 30, 5000));
        Assert.Equal("api/activity?offset=0&limit=15", ActivityApi.Path(new ActivityQuery(Area: ActivityArea.Other), 0, 15));
    }

    [Fact]
    public async Task The_web_reads_the_page_and_downloads_every_match_in_the_pages_words_safe_for_a_spreadsheet()
    {
        Stub api = new(request =>
        {
            int offset = request.RequestUri!.Query.Contains("offset=200") ? 200 : 0;
            int count = offset == 0 ? 200 : 1;
            string items = string.Join(",", Enumerable.Range(0, count).Select(i => Event(
                offset + i, i == 0 ? "=HYPERLINK(\"http://evil\")" : "Ada Obi", offset == 0 && i == 1 ? "mobile" : "web")));
            return $$"""{"items":[{{items}}],"total":201,"actors":[{"kind":"system","id":"system","name":"yára","role":null}]}""";
        });
        AuthState auth = new();
        auth.SetUser(new global::Parrot.Web.Features.Auth.Models.AuthResponse { Token = "t", UserId = "owner", Email = "o@x.ng" });
        ApiActivityLog log = new(new HttpClient(api) { BaseAddress = new Uri("http://api.test/") }, auth);

        ActivityPage page = await log.ListAsync(new ActivityQuery(Limit: 15));
        Assert.Equal((201, ActorKind.System), (page.Total, page.Actors[0].Kind));
        ActivityEvent second = page.Items[1];
        Assert.Equal(("mobile", "Analyst", "Invited Bisi as Analyst"), (second.Client, second.Actor.Detail, ActivityWords.Sentence(second)));
        Assert.Equal("Bearer t", api.Authorization);

        string csv = await log.ExportCsvAsync(new ActivityQuery());
        string[] lines = csv.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(202, lines.Length);
        Assert.Equal("Date and time (UTC),Who,Role,What happened,Area,Made from,Device,What changed", lines[0]);
        Assert.StartsWith("2026-12-09 10:00,\"'=HYPERLINK(\"\"http://evil\"\")\",Analyst,Invited Bisi as Analyst,Team,Web,Web browser,Access: None → Analyst in all workspaces", lines[1]);
        Assert.Contains(",Mobile app,", lines[2]);
    }

    [Theory]
    [InlineData("security.signed_in", "Google", "Signed in with Google")]
    [InlineData("security.signed_in", null, "Signed in")]
    [InlineData("security.device_signed_out", "Pixel 8", "Signed out Pixel 8")]
    [InlineData("security.devices_signed_out", "2 devices", "Signed out their other devices (2 devices)")]
    public void New_kinds_of_event_read_as_sentences(string action, string? detail, string sentence)
    {
        ActivityEvent e = new("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "ada", "Ada"), action, Detail: detail);

        Assert.Equal(sentence, ActivityWords.Sentence(e));
    }

    [Theory]
    [InlineData("web", "Web")]
    [InlineData("mobile", "Mobile app")]
    [InlineData("unknown", null)]
    [InlineData(null, null)]
    public void Where_a_change_was_made_from_reads_as_people_say_it(string? client, string? said) =>
        Assert.Equal(said, ActivityWords.ClientName(client));

    private static string Event(int n, string actor, string client) => $$"""
        {"id":"{{Guid.NewGuid()}}","occurredAt":"2026-12-09T10:00:00Z","actor":{"kind":"person","id":"u{{n}}","name":{{System.Text.Json.JsonSerializer.Serialize(actor)}},"role":"Analyst"},
         "action":"team.invited","subject":"Bisi","detail":"Analyst","changes":[{"field":"Access","from":null,"to":"Analyst in all workspaces"}],
         "link":"/dashboard/settings/team","workspaceId":null,"client":"{{client}}","device":"Web browser"}
        """;

    private sealed class Stub(Func<HttpRequestMessage, string> answer) : HttpMessageHandler
    {
        public string? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorization = request.Headers.Authorization?.ToString();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer(request), Encoding.UTF8, "application/json"),
            });
        }
    }
}
