using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Parrot.Api.Security;
using Parrot.Application.Audit;
using Parrot.Application.Conversations;
using Parrot.Application.Customers;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Services.Auth;
using Test.Parrot.Api.Tests.Services.Teams;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// The activity log's security, team and inbox events: a refused request is logged once a while as who tried, an
// invite that runs out is logged once as yára, and what the team does in a chat names the customer.
public class SecurityTeamInboxActivityTests
{
    private const string Workspace = "ws-1";
    private static readonly Guid WhatsApp = Guid.Parse("33333333-3333-3333-3333-333333333333");

    // ---------------------------------------------------------------- Blocked access

    [Fact]
    public async Task A_refused_request_is_logged_as_who_tried_and_what_and_the_same_again_only_after_a_while()
    {
        RecordingAuditTrail audit = new();
        MemoryCache cache = new(new MemoryCacheOptions());
        HttpContext Request(string user, string path)
        {
            DefaultHttpContext http = new()
            {
                RequestServices = new ServiceCollection().AddSingleton<IAuditTrail>(audit).AddSingleton<IMemoryCache>(cache).BuildServiceProvider(),
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, user), new Claim(WorkspaceClaims.WorkspaceId, Workspace)], "test")),
            };
            http.Request.Method = "POST";
            http.Request.Path = path;
            return http;
        }

        await BlockedAccess.RecordAsync(Request("ada", "/api/team/invites"), BlockedAccess.Describe(WorkspacePermissions.TeamManage));
        await BlockedAccess.RecordAsync(Request("ada", "/api/team/invites"), BlockedAccess.Describe(WorkspacePermissions.TeamManage));
        await BlockedAccess.RecordAsync(Request("bisi", "/api/team/invites"), BlockedAccess.Describe(WorkspacePermissions.TeamManage));
        await BlockedAccess.RecordAsync(Request("ada", "/api/conversations/x/messages"), BlockedAccess.Describe(WorkspacePermissions.ConversationsReply));

        Assert.Equal(
            [("ada", "Manage the team"), ("bisi", "Manage the team"), ("ada", "Send manual replies")],
            audit.Entries.Select(e => (e.Actor!, e.Subject!)));
        Assert.All(audit.Entries, e => Assert.Equal((AuditActions.AccessBlocked, Workspace), (e.Action, e.WorkspaceId)));
        Assert.Equal("POST /api/team/invites", audit.Entries[0].Detail);
    }

    [Fact]
    public async Task A_request_without_a_person_or_services_is_refused_without_logging()
    {
        await BlockedAccess.RecordAsync(new DefaultHttpContext { RequestServices = null! }, "Anything");

        RecordingAuditTrail audit = new();
        DefaultHttpContext anonymous = new() { RequestServices = new ServiceCollection().AddSingleton<IAuditTrail>(audit).BuildServiceProvider() };
        await BlockedAccess.RecordAsync(anonymous, "Anything");

        Assert.Empty(audit.Entries);
    }

    // ---------------------------------------------------------------- Invites that run out

    [Fact]
    public async Task An_invite_that_runs_out_is_logged_once_at_that_time_as_yara_and_again_if_sent_again_and_left_again()
    {
        ManualClock clock = new();
        FakeTeamRepository team = new();
        MemoryAuditStore store = new();
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        Mock<IWorkspaceRepository> workspaces = new();
        Mock<ITeamRepository> grants = new();
        grants.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        AuditTrail trail = new(store, users.Object, grants.Object, workspaces.Object, new FakeClient(), clock, Mock.Of<IAppLogger<AuditTrail>>());
        InviteExpiries expiries = new(team, trail, clock);

        DateTime ranOut = clock.GetUtcNow().UtcDateTime.AddHours(-2);
        TeamInvite left = Invite("ada@example.com", "Ada Obi", ranOut);
        team.Invites.Add(left);
        team.Invites.Add(Invite("bisi@example.com", "Bisi", ranOut, accepted: true));
        team.Invites.Add(Invite("chi@example.com", "Chi", clock.GetUtcNow().UtcDateTime.AddDays(2)));

        await expiries.RecordDueAsync();
        await expiries.RecordDueAsync();

        AuditEvent logged = Assert.Single(store.Events);
        Assert.Equal(("owner-1", AuditActions.TeamInviteExpired, "Ada Obi (ada@example.com)", "system", "yára"),
            (logged.OwnerId, logged.Action, logged.Subject, logged.ActorKind, logged.ActorName));
        Assert.Equal(ranOut, logged.OccurredAt);

        // Sent again, and left to run out again: a second event.
        left.ExpiresAt = clock.GetUtcNow().UtcDateTime.AddDays(7);
        clock.Advance(TimeSpan.FromDays(7.5));
        await expiries.RecordDueAsync();
        Assert.Equal(2, store.Events.Count);
    }

    private static TeamInvite Invite(string email, string name, DateTime expiresAt, bool accepted = false) => new()
    {
        OwnerId = "owner-1",
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        FullName = name,
        TokenHash = Guid.NewGuid().ToString("N"),
        InvitedByUserId = "owner-1",
        CreatedAt = expiresAt.AddDays(-7),
        ExpiresAt = expiresAt,
        AcceptedAt = accepted ? expiresAt.AddDays(-1) : null,
    };

    // ---------------------------------------------------------------- Inbox

    [Fact]
    public async Task What_the_team_does_in_a_chat_names_the_customer_from_the_customer_list_or_the_channel()
    {
        RecordingAuditTrail audit = new();
        Mock<ICustomerRepository> customers = new();
        customers.Setup(c => c.FindByIdentityAsync(Workspace, WhatsApp, "2348012345678", It.IsAny<CancellationToken>()))
            .ReturnsAsync((new Customer { WorkspaceId = Workspace, Name = "Ada Obi" }, new List<CustomerLink>()));
        InboxActivity inbox = new(audit, customers.Object);

        await inbox.NoteAddedAsync(Workspace, WhatsApp, "2348012345678", "Wants the blue one.\n\nCall   back " + new string('x', 200));
        await inbox.NoteDeletedAsync(Workspace, WhatsApp, "2348012345678");
        await inbox.PinnedAsync(Workspace, WhatsApp, "2348099999999", pinned: true);
        await inbox.PinnedAsync(Workspace, WhatsApp, "2348099999999", pinned: false);
        await inbox.TakenOverAsync(Workspace, WhatsApp, "2348012345678", minutes: null);

        Assert.Equal(
            [
                (AuditActions.InboxNoteAdded, "Ada Obi"), (AuditActions.InboxNoteDeleted, "Ada Obi"),
                (AuditActions.InboxPinned, "2348099999999"), (AuditActions.InboxUnpinned, "2348099999999"),
                (AuditActions.InboxTakenOver, "Ada Obi"),
            ],
            audit.Entries.Select(e => (e.Action, e.Subject!)));

        // A note shows as one short line.
        string note = audit.Single(AuditActions.InboxNoteAdded).Detail!;
        Assert.StartsWith("Wants the blue one. Call back x", note);
        Assert.Equal(120, note.Length);
        Assert.EndsWith("…", note);
        Assert.Null(audit.Single(AuditActions.InboxTakenOver).Detail);
        Assert.All(audit.Entries, e => Assert.Equal(Workspace, e.WorkspaceId));
    }

    // ---------------------------------------------------------------- Sentences

    [Fact]
    public void The_log_reads_the_new_types_as_sentences_in_their_areas()
    {
        static string Say(string action, string? subject = null, string? detail = null) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "ada", "Ada"), action, subject, detail));

        Assert.Equal("Was blocked: Manage the team isn't part of their access", Say("security.access_blocked", "Manage the team"));
        Assert.Equal("Ada Obi (ada@example.com)'s invite expired without being accepted", Say("team.invite_expired", "Ada Obi (ada@example.com)"));
        Assert.Equal("Changed Ada's role", Say("team.role_changed", "Ada"));
        Assert.Equal("Gave the Sales role more permissions (2 people have this role)", Say("team.permissions_granted", "Sales", "2 people have this role"));
        Assert.Equal("Took permissions away from the Sales role (1 person has this role)", Say("team.permissions_revoked", "Sales", "1 person has this role"));
        Assert.Equal("Took over Ada Obi's chat from the AI for 30 minutes", Say("inbox.taken_over", "Ada Obi", "30 minutes"));
        Assert.Equal("Handed Ada Obi's chat back to the AI", Say("inbox.ai_resumed", "Ada Obi"));
        Assert.Equal("Added a note to Ada Obi's chat: Call back", Say("inbox.note_added", "Ada Obi", "Call back"));
        Assert.Equal("Pinned Ada Obi's chat", Say("inbox.pinned", "Ada Obi"));
        Assert.Equal("Answered an agent's question in Ada Obi's chat: Yes", Say("agents.question_answered", "Ada Obi", "Yes"));
        Assert.Equal("Closed an agent's question in Ada Obi's chat without answering", Say("agents.question_dismissed", "Ada Obi"));

        Assert.Equal(ActivityArea.Inbox, ActivityWords.AreaOf("inbox.pinned"));
        Assert.Equal("inbox", ActivityWords.AreaKey(ActivityArea.Inbox));
        Assert.Contains("inbox", AuditActions.Areas);
    }
}
