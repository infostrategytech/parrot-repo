using Microsoft.Extensions.Options;
using Moq;
using Parrot.Application.Agents;
using Parrot.Application.Audit;
using Parrot.Application.DTOs.Agents;
using Parrot.Application.Integrations;
using Parrot.Application.Logging;
using Parrot.Application.Messaging;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Parrot.Web.Features.Settings;

namespace Test.Parrot.Api.Tests.Audit;

/// <summary>
/// What the agents' screens put in the activity log: each change once it's saved, by whoever is signed in, in the
/// agent's workspace; an edit says what it changed in the screens' own words; nothing is logged for a change refused
/// or for a save that changed nothing.
/// </summary>
public class AgentActivityTests
{
    private const string Workspace = "ws-1";

    private readonly Mock<IAgentRepository> _repository = new();
    private readonly RecordingAuditTrail _audit = new();
    private readonly AgentService _sut;

    public AgentActivityTests()
    {
        _sut = new AgentService(_repository.Object, new Mock<IMessageBus>().Object, Options.Create(new KafkaSettings()),
            new Mock<IAppLogger<AgentService>>().Object, _audit);
    }

    private Agent Holds(bool draft = false, bool active = true)
    {
        Agent agent = new()
        {
            Id = Guid.NewGuid(),
            WorkspaceId = Workspace,
            Name = "Nova",
            Description = "Answers questions.",
            MascotUrl = "/a.png",
            Channels = ["whatsapp"],
            SettingsJson = AgentSettingsJson.Write(Settings()),
            IsDraft = draft,
            IsActive = active,
        };
        _repository.Setup(r => r.GetByIdAsync(agent.Id)).ReturnsAsync(agent);
        return agent;
    }

    private static AgentSettingsDto Settings(string tone = "Warm", bool refunds = false) => new() { Tone = tone, CanApproveRefunds = refunds };

    private static AgentInfo Same(Agent agent, AgentSettingsDto? settings = null, string? name = null, List<string>? channels = null) => new()
    {
        Name = name ?? agent.Name,
        Description = agent.Description,
        MascotUrl = agent.MascotUrl,
        SupportsHumanTakeover = agent.SupportsHumanTakeover,
        Channels = channels ?? agent.Channels.ToList(),
        Settings = settings ?? Settings(),
    };

    [Fact]
    public async Task Creating_an_agent_is_logged_in_its_workspace()
    {
        await _sut.CreateAsync(Workspace, "owner-1", new AgentInfo { Name = " Atlas ", Description = "", MascotUrl = "/b.png", SupportsHumanTakeover = false });

        RecordingAuditTrail.Entry entry = _audit.Single(AuditActions.AgentCreated);
        Assert.Equal("signed-in", entry.Kind);
        Assert.Equal(Workspace, entry.WorkspaceId);
        Assert.Equal("Atlas", entry.Subject);
    }

    [Fact]
    public async Task An_edit_lists_what_changed_in_the_screens_words()
    {
        Agent agent = Holds();

        await _sut.UpdateAsync(Workspace, "owner-1", agent.Id,
            Same(agent, Settings(tone: "Upbeat", refunds: true), name: "Nova 2", channels: ["whatsapp", "instagram"]));

        RecordingAuditTrail.Entry entry = _audit.Single(AuditActions.AgentEdited);
        Assert.Equal("Nova", entry.Subject);
        Assert.Equal(
        [
            new AuditChange("Name", "Nova", "Nova 2"),
            new AuditChange("Channels", "WhatsApp", "WhatsApp, Instagram"),
            new AuditChange("Tone", "Warm", "Upbeat"),
            new AuditChange("Can approve refunds", "No", "Yes"),
        ], entry.Changes);
    }

    [Fact]
    public async Task A_save_that_changes_nothing_isnt_logged()
    {
        Agent agent = Holds();

        await _sut.UpdateAsync(Workspace, "owner-1", agent.Id, Same(agent));

        Assert.Empty(_audit.Entries);
    }

    [Fact]
    public async Task A_new_look_shows_as_changed_without_the_image_addresses()
    {
        Agent agent = Holds();
        AgentInfo info = Same(agent);
        info.MascotUrl = "/c.png";

        await _sut.UpdateAsync(Workspace, "owner-1", agent.Id, info);

        Assert.Equal([new AuditChange("Look", "Previous look", "New look")], _audit.Single(AuditActions.AgentEdited).Changes);
    }

    [Fact]
    public async Task Turning_on_and_off_is_logged_only_when_it_changes_whether_the_agent_answers()
    {
        Agent agent = Holds(active: true);
        await _sut.SetLiveAsync(Workspace, "owner-1", agent.Id, true);
        Assert.Empty(_audit.Entries);

        await _sut.SetLiveAsync(Workspace, "owner-1", agent.Id, false);
        Assert.Equal("Nova", _audit.Single(AuditActions.AgentTurnedOff).Subject);

        await _sut.SetLiveAsync(Workspace, "owner-1", agent.Id, true);
        _audit.Single(AuditActions.AgentTurnedOn);
    }

    [Fact]
    public async Task Publishing_a_draft_is_turning_it_on()
    {
        Agent agent = Holds(draft: true, active: false);

        await _sut.SetLiveAsync(Workspace, "owner-1", agent.Id, true);

        _audit.Single(AuditActions.AgentTurnedOn);
    }

    [Fact]
    public async Task Deleting_is_logged_and_a_refused_change_is_not()
    {
        Agent agent = Holds();
        await _sut.DeleteAsync(Workspace, "owner-1", agent.Id);
        Assert.Equal("Nova", _audit.Single(AuditActions.AgentDeleted).Subject);

        Agent theirs = Holds();
        theirs.WorkspaceId = "someone-else";
        await Assert.ThrowsAsync<ForbiddenException>(() => _sut.DeleteAsync(Workspace, "owner-1", theirs.Id));
        Assert.Single(_audit.Entries);
    }

    [Fact]
    public void The_log_reads_the_new_types_as_sentences()
    {
        static string Say(string action, string? subject = null, string? detail = null) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "u", "Ada"), action, subject, detail));

        Assert.Equal("Deleted the AI agent Nova", Say("agents.deleted", "Nova"));
        Assert.Equal("Approved Nova's request: Refund above the limit", Say("agents.approval_allowed", "Nova", "Refund above the limit"));
        Assert.Equal("Turned down Nova's request", Say("agents.approval_declined", "Nova"));
        Assert.Equal("Added Tolu Ade as a customer", Say("customers.added", "Tolu Ade"));
        Assert.Equal("Merged Ada IG into Ada WA", Say("customers.merged", "Ada IG into Ada WA"));
        Assert.Equal("Separated Ada IG from Ada WA", Say("customers.separated", "Ada IG from Ada WA"));
        Assert.Equal("Added Quilted bag to Products & Services", Say("catalog.item_added", "Quilted bag"));
        Assert.Equal("Published Quilted bag", Say("catalog.item_published", "Quilted bag"));
        Assert.Equal(ActivityArea.Products, ActivityWords.AreaOf("catalog.item_added"));
    }
}
