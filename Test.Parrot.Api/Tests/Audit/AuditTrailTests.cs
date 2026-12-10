using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Audit;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Auth;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// The activity log's recorder: who did it (as they were then), their role in that business, where from (web or the
// phone app), which businesses a personal change shows in, and that recording never breaks the change it describes.
public class AuditTrailTests
{
    private static readonly Guid Closer = Guid.NewGuid();

    private readonly MemoryAuditStore _store = new();
    private readonly FakeClient _client = new();
    private readonly ManualClock _clock = new();
    private readonly Mock<UserManager<ApplicationUser>> _users;
    private readonly Mock<ITeamRepository> _team = new();
    private readonly Mock<IWorkspaceRepository> _workspaces = new();
    private readonly AuditTrail _sut;

    private static readonly ApplicationUser Owner = new() { Id = "owner", Email = "tolu@adire.ng", FirstName = "Tolu", LastName = "Adeyemi" };
    private static readonly ApplicationUser Ada = new() { Id = "ada", Email = "ada@adire.ng", FirstName = "Ada", LastName = "Obi" };
    private static readonly ApplicationUser NoName = new() { Id = "kemi", Email = "kemi@adire.ng" };

    public AuditTrailTests()
    {
        _users = new Mock<UserManager<ApplicationUser>>(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        foreach (ApplicationUser user in new[] { Owner, Ada, NoName })
        {
            _users.Setup(u => u.FindByIdAsync(user.Id)).ReturnsAsync(user);
        }

        _team.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        _team.Setup(t => t.ListGrantsForUserAsync(It.IsAny<string>())).ReturnsAsync([]);
        _workspaces.Setup(w => w.ListByOwnerAsync(It.IsAny<string>())).ReturnsAsync([]);
        _workspaces.Setup(w => w.ListByOwnerAsync("owner")).ReturnsAsync([Workspace("ws-1")]);
        _workspaces.Setup(w => w.GetByIdAsync("ws-1")).ReturnsAsync(Workspace("ws-1"));
        _sut = new AuditTrail(_store, _users.Object, _team.Object, _workspaces.Object, _client, _clock, Mock.Of<IAppLogger<AuditTrail>>());
    }

    [Fact]
    public async Task An_event_keeps_who_did_it_their_role_when_and_where_from()
    {
        _client.Client = "mobile";
        _client.DeviceName = "Pixel 8";

        await _sut.RecordAsync("owner", "ws-1", "owner", AuditActions.TeamInvited, "Ada Obi (ada@adire.ng)", "Analyst",
            [new AuditChange("Access", null, "Analyst in all workspaces, all channels")]);

        AuditEvent e = Assert.Single(_store.Events);
        Assert.Equal(("owner", "ws-1", "person", "owner", "Tolu Adeyemi", "Owner"), (e.OwnerId, e.WorkspaceId, e.ActorKind, e.ActorId, e.ActorName, e.ActorRole));
        Assert.Equal((AuditActions.TeamInvited, "Ada Obi (ada@adire.ng)", "Analyst"), (e.Action, e.Subject, e.Detail));
        Assert.Equal(("mobile", "Pixel 8"), (e.Client, e.Device));
        Assert.Equal(_clock.Now.UtcDateTime, e.OccurredAt);
        Assert.Equal("/dashboard/settings/team", e.Link);

        AuditEventResponse read = AuditTrail.ToResponse(e);
        Assert.Equal(new AuditChange("Access", null, "Analyst in all workspaces, all channels"), Assert.Single(read.Changes));
    }

    [Theory]
    [InlineData("web", "web")]
    [InlineData("mobile", "mobile")]
    [InlineData("curl/8.4", "unknown")]
    [InlineData("unknown", "unknown")]
    public async Task Only_web_and_mobile_are_kept_as_said_anything_else_is_unknown(string said, string kept)
    {
        _client.Client = said;

        await _sut.RecordAsync("owner", null, "owner", AuditActions.BusinessProfileChanged);

        Assert.Equal(kept, Assert.Single(_store.Events).Client);
    }

    [Fact]
    public async Task A_member_is_named_by_their_role_in_that_business_and_a_workspace_grant_wins_there()
    {
        OwnerRole closers = new() { Id = Closer, OwnerId = "owner", Name = "Closers", NormalizedName = "CLOSERS" };
        _team.Setup(t => t.GetRoleAsync("owner", Closer)).ReturnsAsync(closers);
        _team.Setup(t => t.ListGrantsAsync("owner", "ada")).ReturnsAsync(
        [
            new WorkspaceGrant { OwnerId = "owner", UserId = "ada", WorkspaceId = null, SystemRole = "analyst" },
            new WorkspaceGrant { OwnerId = "owner", UserId = "ada", WorkspaceId = "ws-1", CustomRoleId = Closer },
        ]);

        await _sut.RecordAsync("owner", "ws-1", "ada", AuditActions.ChannelConnected, "WhatsApp");
        await _sut.RecordAsync("owner", "ws-2", "ada", AuditActions.ChannelConnected, "WhatsApp");

        Assert.Equal(["Closers", "Analyst"], _store.Events.Select(e => e.ActorRole));
        Assert.All(_store.Events, e => Assert.Equal("Ada Obi", e.ActorName));
    }

    [Fact]
    public async Task Someone_without_a_name_is_shown_by_their_email_and_yara_itself_by_name()
    {
        await _sut.RecordAsync("owner", null, "kemi", AuditActions.TeamJoined);
        await _sut.RecordAsync("owner", null, null, AuditActions.ChannelDisconnected, "TikTok");

        Assert.Equal(("kemi@adire.ng", "person"), (_store.Events[0].ActorName, _store.Events[0].ActorKind));
        Assert.Equal(("yára", "system", null), (_store.Events[1].ActorName, _store.Events[1].ActorKind, _store.Events[1].ActorId));
        Assert.Equal("system", AuditTrail.ToResponse(_store.Events[1]).Actor.Id);
    }

    [Fact]
    public async Task A_change_in_a_workspace_goes_to_its_owners_log_and_names_who_is_signed_in()
    {
        _client.UserId = "owner";

        await _sut.RecordWorkspaceChangeAsync("ws-1", AuditActions.ChannelDisconnected, "Instagram (@adirehouse)");
        await _sut.RecordInWorkspaceAsync("gone", "owner", AuditActions.ChannelDisconnected);

        AuditEvent e = Assert.Single(_store.Events);
        Assert.Equal(("owner", "ws-1", "owner", "Instagram (@adirehouse)"), (e.OwnerId, e.WorkspaceId, e.ActorId, e.Subject));
    }

    [Fact]
    public async Task A_personal_change_shows_in_every_business_the_person_is_in_with_their_role_in_each()
    {
        // Ada owns her own business, and is in Tolu's team (as an Analyst) and Bisi's (as a Closer).
        _workspaces.Setup(w => w.ListByOwnerAsync("ada")).ReturnsAsync([Workspace("ada-ws", "ada")]);
        _team.Setup(t => t.GetRoleAsync("bisi", Closer)).ReturnsAsync(new OwnerRole { Id = Closer, OwnerId = "bisi", Name = "Closer", NormalizedName = "CLOSER" });
        _team.Setup(t => t.ListGrantsForUserAsync("ada")).ReturnsAsync(
        [
            new WorkspaceGrant { OwnerId = "owner", UserId = "ada", SystemRole = "analyst" },
            new WorkspaceGrant { OwnerId = "owner", UserId = "ada", WorkspaceId = "ws-1", SystemRole = "analyst" },
            new WorkspaceGrant { OwnerId = "bisi", UserId = "ada", CustomRoleId = Closer },
        ]);

        await _sut.RecordForPersonAsync("ada", AuditActions.SignedIn, "Google");

        Assert.Equal(3, _store.Events.Count);
        Assert.Equal(
            new Dictionary<string, string?> { ["ada"] = "Owner", ["owner"] = "Analyst", ["bisi"] = "Closer" },
            _store.Events.ToDictionary(e => e.OwnerId, e => e.ActorRole));
        Assert.All(_store.Events, e => Assert.Equal((AuditActions.SignedIn, "Google", "ada", null as string), (e.Action, e.Detail, e.ActorId, e.WorkspaceId)));
    }

    [Fact]
    public async Task Someone_in_no_business_yet_leaves_nothing_to_log()
    {
        await _sut.RecordForPersonAsync("kemi", AuditActions.PasswordChanged);
        await _sut.RecordForPersonAsync("nobody", AuditActions.PasswordChanged);

        Assert.Empty(_store.Events);
    }

    [Fact]
    public async Task A_log_that_cant_be_written_never_fails_the_change_it_describes()
    {
        _store.Fail = true;

        await _sut.RecordAsync("owner", null, "owner", AuditActions.TeamRemoved, "Ada Obi");
        await _sut.RecordForPersonAsync("owner", AuditActions.PasswordChanged);
        await _sut.RecordWorkspaceChangeAsync("ws-1", AuditActions.ToolConnected);

        Assert.Empty(_store.Events);
    }

    [Fact]
    public async Task Long_values_are_cut_to_fit_rather_than_refused()
    {
        _client.DeviceName = new string('x', 500);

        await _sut.RecordAsync("owner", null, "owner", AuditActions.TeamInvited, new string('s', 400), new string('d', 300));

        AuditEvent e = Assert.Single(_store.Events);
        Assert.Equal((300, 200, 120), (e.Subject!.Length, e.Detail!.Length, e.Device!.Length));
    }

    [Fact]
    public async Task Only_the_owner_reads_the_log()
    {
        Workspace ws = Workspace("ws-1");
        WorkspaceAccess member = new(ws, "Analyst", new HashSet<string>(), new HashSet<string>(), null);

        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.ListAsync(member, new AuditQuery()));
        await _sut.ListAsync(WorkspaceAccess.ForOwner(ws), new AuditQuery());
    }

    [Fact]
    public async Task The_owner_reads_their_own_business_only_newest_first_with_everyone_in_it()
    {
        await _sut.RecordAsync("owner", null, "owner", AuditActions.TeamInvited, "Ada");
        _clock.Advance(TimeSpan.FromMinutes(1));
        await _sut.RecordAsync("owner", null, "ada", AuditActions.TeamJoined);
        await _sut.RecordAsync("someone-else", null, "kemi", AuditActions.TeamJoined);

        AuditPageResponse page = await _sut.ListAsync(WorkspaceAccess.ForOwner(Workspace("ws-1")), new AuditQuery(Limit: 1000, Offset: -4));

        Assert.Equal([AuditActions.TeamJoined, AuditActions.TeamInvited], page.Items.Select(i => i.Action));
        Assert.Equal(2, page.Total);
        Assert.Equal(["ada", "owner"], page.Actors.Select(a => a.Id));
    }

    // ---- Events from the catalog service (Products & Services) ----

    private static CatalogEventMessage CatalogEvent(string json, string type = "ItemActivity", Guid? id = null, string? user = "ada", Guid? workspace = null) => new(
        id ?? Guid.NewGuid(), "owner", workspace, user, type, new DateTime(2026, 12, 9, 14, 0, 0, DateTimeKind.Utc),
        System.Text.Json.JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void A_catalog_item_activity_reads_as_a_log_entry()
    {
        Guid workspace = Guid.NewGuid();
        AuditImport import = CatalogActivity.ToImport(CatalogEvent("""
            {"action":"edited","name":"Quilted bag","changes":[{"field":"Price","from":"NGN 4,000","to":"NGN 4,500"}],"client":"mobile","device":"Pixel 8"}
            """, workspace: workspace))!;

        Assert.Equal((AuditActions.CatalogItemEdited, "Quilted bag", workspace.ToString("D"), "owner", "ada", "mobile", "Pixel 8"),
            (import.Action, import.Subject, import.WorkspaceId, import.OwnerId, import.ActorUserId, import.Client, import.Device));
        Assert.Equal([new AuditChange("Price", "NGN 4,000", "NGN 4,500")], import.Changes);
    }

    [Theory]
    [InlineData("ProductUpdated", """{"action":"edited","name":"Bag"}""")]
    [InlineData("ItemActivity", """{"action":"retyped","name":"Bag"}""")]
    [InlineData("ItemActivity", """[]""")]
    public void Row_changes_and_unknown_actions_are_not_logged(string type, string payload)
    {
        Assert.Null(CatalogActivity.ToImport(CatalogEvent(payload, type)));
    }

    [Fact]
    public async Task A_catalog_event_is_logged_once_with_its_own_time_actor_role_and_app()
    {
        _workspaces.Setup(w => w.GetByIdAsync(It.IsAny<string>())).ReturnsAsync(Workspace("ws-1"));
        _client.Client = "web";
        AuditImport import = CatalogActivity.ToImport(CatalogEvent("""{"action":"added","name":"Quilted bag","client":"mobile","device":"Pixel 8"}""", user: "owner", workspace: Guid.NewGuid()))!;

        await _sut.RecordImportedAsync(import);
        await _sut.RecordImportedAsync(import);

        AuditEvent e = Assert.Single(_store.Events);
        Assert.Equal((import.Id, new DateTime(2026, 12, 9, 14, 0, 0), "owner", "ws-1"), (e.Id, e.OccurredAt, e.OwnerId, e.WorkspaceId));
        Assert.Equal(("person", "owner", "Tolu Adeyemi", "Owner"), (e.ActorKind, e.ActorId, e.ActorName, e.ActorRole));
        // Where the item was changed from, not where this server read it.
        Assert.Equal(("mobile", "Pixel 8"), (e.Client, e.Device));
        Assert.Equal((AuditActions.CatalogItemAdded, "Quilted bag", "/dashboard/products"), (e.Action, e.Subject, e.Link));
    }

    [Fact]
    public async Task A_catalog_change_by_a_service_token_is_yaras_and_an_unknown_workspace_goes_to_the_owner_named()
    {
        AuditImport import = CatalogActivity.ToImport(CatalogEvent("""{"action":"deleted","name":"Old tote"}""", user: Guid.NewGuid().ToString(), workspace: Guid.NewGuid()))!;

        await _sut.RecordImportedAsync(import);

        AuditEvent e = Assert.Single(_store.Events);
        Assert.Equal(("owner", null, "system", null, "yára"), (e.OwnerId, e.WorkspaceId, e.ActorKind, e.ActorId, e.ActorName));
        Assert.Equal("unknown", e.Client);
    }

    private static Workspace Workspace(string id, string owner = "owner") => new() { Id = id, OwnerId = owner, Name = id };
}
