using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Audit;
using Parrot.Application.Messaging;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Services.Auth;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// Omni-AI's activity.events into the activity log: what agents do that never reaches Parrot's API, logged once each,
// as the agent (or yára), at the time it happened, naming the tool in words and the customer's chat.
public class OmniAgentActivityTests
{
    private const string Ws = "ws-1";
    private const string Connection = "53d047a3-0000-4000-8000-000000000001";

    private static AgentActivityMessage Read(string json) =>
        JsonSerializer.Deserialize<AgentActivityMessage>(json, MessageJson.Options)!;

    private static string Event(string type, string actor, string subject, string? detail = null, bool inChat = true, string id = "1b4e28ba-2fa1-4c2d-8b3e-6f9e1c2a7d10") => $$"""
        {
          "schema_version": 1,
          "event_id": "{{id}}",
          "type": "{{type}}",
          "workspace_id": "{{Ws}}",
          "occurred_at": "2026-12-11T10:15:00Z",
          "actor": {{actor}},
          "subject": "{{subject}}",
          {{(detail is null ? "" : $"\"detail\": \"{detail}\",")}}
          {{(inChat ? $"\"conversation\": {{ \"connection_id\": \"{Connection}\", \"sender\": \"2348012345678\" }}," : "")}}
          "severity": "high"
        }
        """;

    private const string Cunha = """{ "kind": "agent", "id": "agt_01M6", "name": "Cunha" }""";
    private const string Yara = """{ "kind": "system" }""";
    private const string Owner = """{ "kind": "person", "id": "owner-1" }""";

    [Fact]
    public void Omnis_message_reads_as_sent()
    {
        AgentActivityMessage m = Read(Event("agents.tool_denied", Cunha, "payments.refund", "amount 200000 exceeds the automatic limit 100000"));

        Assert.Equal((1, "agents.tool_denied", Ws, "Cunha", "agt_01M6"), (m.SchemaVersion, m.Type, m.WorkspaceId, m.Actor!.Name, m.Actor.Id));
        Assert.Equal(new DateTime(2026, 12, 11, 10, 15, 0, DateTimeKind.Utc), m.OccurredAt.ToUniversalTime());
        Assert.Equal((Guid.Parse(Connection), "2348012345678"), AgentActivity.ConversationOf(m));
    }

    [Fact]
    public void A_refused_tool_is_the_agents_entry_naming_the_tool_in_words_and_the_customers_chat()
    {
        AuditImport entry = AgentActivity.ToImport(
            Read(Event("agents.tool_denied", Cunha, "payments.refund", "amount 200000 exceeds the automatic limit 100000")), "Ada Obi")!;

        Assert.Equal(Guid.Parse("1b4e28ba-2fa1-4c2d-8b3e-6f9e1c2a7d10"), entry.Id);
        Assert.Equal((AuditActions.AgentToolDenied, "the refund tool", "amount 200000 exceeds the automatic limit 100000 (Ada Obi's chat)"),
            (entry.Action, entry.Subject, entry.Detail));
        Assert.Equal(("agt_01M6", "Cunha", (string?)null), (entry.AgentId, entry.AgentName, entry.ActorUserId));
        Assert.Equal(new DateTime(2026, 12, 11, 10, 15, 0, DateTimeKind.Utc), entry.OccurredAt);
    }

    [Fact]
    public void Each_type_reads_its_own_way()
    {
        AuditImport approval = AgentActivity.ToImport(Read(Event("agents.question_asked", Cunha, "bookings.create_appointment", "needs approval")), null)!;
        Assert.Equal(("the booking tool", "needs approval"), (approval.Subject, approval.Detail));

        // A question to the owner is yára's, about a topic (not a tool), and not in a chat.
        AuditImport question = AgentActivity.ToImport(Read(Event("agents.question_asked", Yara, "Delivery to Abuja",
            "Asked the owner something the business's knowledge doesn't answer", inChat: false)), null)!;
        Assert.Equal(("Delivery to Abuja", (string?)null, (string?)null), (question.Subject, question.AgentId, question.AgentName));

        AuditImport handoff = AgentActivity.ToImport(Read(Event("agents.handoff", Cunha, "Team")), "Ada Obi")!;
        Assert.Equal(("Team", "Handed the conversation to Team (Ada Obi's chat)"), (handoff.Subject, handoff.Detail));

        AuditImport note = AgentActivity.ToImport(Read(Event("agents.tool_executed", Cunha, "memory.write")), "2348012345678")!;
        Assert.Equal(("the customer notes tool", "in 2348012345678's chat"), (note.Subject, note.Detail));

        Assert.Equal("the create thing tool", AgentActivity.ToolName("other.create_thing"));
    }

    [Fact]
    public void A_long_reason_is_cut_so_the_chat_still_shows()
    {
        AuditImport entry = AgentActivity.ToImport(Read(Event("agents.tool_failed", Cunha, "payments.refund", new string('x', 200))), "Ada Obi")!;

        Assert.Equal(200, entry.Detail!.Length);
        Assert.EndsWith("… (Ada Obi's chat)", entry.Detail);
    }

    [Theory]
    [InlineData("agents.deployed")]
    [InlineData("something.else")]
    public void A_type_this_doesnt_know_isnt_logged(string type) =>
        Assert.Null(AgentActivity.ToImport(Read(Event(type, Cunha, "x")), null));

    [Fact]
    public void An_event_without_an_id_or_workspace_isnt_logged()
    {
        Assert.Null(AgentActivity.ToImport(Read(Event("agents.handoff", Cunha, "Team", id: "not-a-guid")), null));
        Assert.Null(AgentActivity.ToImport(Read(Event("agents.handoff", Cunha, "Team").Replace($"\"{Ws}\"", "\"\"")), null));
    }

    [Fact]
    public async Task It_is_logged_once_as_the_agent_in_the_workspaces_business_at_its_own_time()
    {
        MemoryAuditStore store = new();
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        Mock<IWorkspaceRepository> workspaces = new();
        workspaces.Setup(w => w.GetByIdAsync(Ws)).ReturnsAsync(new Workspace { Id = Ws, OwnerId = "owner-1", Name = "Adire House" });
        Mock<ITeamRepository> team = new();
        team.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        AuditTrail trail = new(store, users.Object, team.Object, workspaces.Object, new FakeClient(), new ManualClock(),
            Mock.Of<global::Parrot.Application.Logging.IAppLogger<AuditTrail>>());

        AuditImport entry = AgentActivity.ToImport(Read(Event("agents.tool_denied", Cunha, "payments.refund", "over the limit")), "Ada Obi")!;
        await trail.RecordImportedAsync(entry);
        await trail.RecordImportedAsync(entry);

        AuditEvent logged = Assert.Single(store.Events);
        Assert.Equal(("owner-1", Ws, AuditActorKinds.Agent, "agent:agt_01M6", "Cunha", (string?)null),
            (logged.OwnerId, logged.WorkspaceId, logged.ActorKind, logged.ActorId, logged.ActorName, logged.ActorRole));
        Assert.Equal(new DateTime(2026, 12, 11, 10, 15, 0, DateTimeKind.Utc), logged.OccurredAt);
        Assert.Equal("/dashboard/ai-operations", logged.Link);

        // yára's question is logged as yára.
        await trail.RecordImportedAsync(AgentActivity.ToImport(Read(Event("agents.question_asked", Yara, "Delivery to Abuja",
            inChat: false, id: "2b4e28ba-2fa1-4c2d-8b3e-6f9e1c2a7d10")), null)!);
        Assert.Equal(AuditActorKinds.System, store.Events[1].ActorKind);
    }

    [Fact]
    public void The_log_reads_them_as_sentences()
    {
        static string Say(string action, string? subject, string? detail, ActorKind kind = ActorKind.Agent) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(kind, "agent:1", "Cunha"), action, subject, detail));

        Assert.Equal("Wasn't allowed to use the refund tool: over the limit (Ada Obi's chat)",
            Say("agents.tool_denied", "the refund tool", "over the limit (Ada Obi's chat)"));
        Assert.Equal("Asked for approval to use the refund tool: amount over the limit",
            Say("agents.question_asked", "the refund tool", "amount over the limit"));
        Assert.Equal("Asked you about Delivery to Abuja, which the business's knowledge doesn't answer",
            Say("agents.question_asked", "Delivery to Abuja", "Asked the owner something", ActorKind.System));
        Assert.Equal("Handed the conversation to the team (Ada Obi's chat)",
            Say("agents.handoff", "Team", "Handed the conversation to the team (Ada Obi's chat)"));
        Assert.Equal("Used the customer notes tool (in Ada Obi's chat)", Say("agents.tool_executed", "the customer notes tool", "in Ada Obi's chat"));
        Assert.Equal("Tried to use the refund tool, but it failed: declined", Say("agents.tool_failed", "the refund tool", "declined"));
        Assert.Equal(ActivityArea.Agents, ActivityWords.AreaOf("agents.tool_denied"));
    }

    [Theory]
    [InlineData("knowledge.ingestion_completed", AuditActions.KnowledgeIngestionCompleted)]
    [InlineData("knowledge.ingestion_failed", AuditActions.KnowledgeIngestionFailed)]
    [InlineData("knowledge.suggestion_approved", AuditActions.KnowledgeSuggestionApproved)]
    [InlineData("knowledge.suggestion_rejected", AuditActions.KnowledgeSuggestionRejected)]
    [InlineData("knowledge.suggestion_published", AuditActions.KnowledgeSuggestionPublished)]
    public void A_knowledge_event_is_logged_as_the_person_with_its_subject_as_sent(string type, string action)
    {
        AuditImport entry = AgentActivity.ToImport(Read(Event(type, Owner, "menu.pdf, adirehouse.ng", "Found 12 details", inChat: false)), null)!;

        Assert.Equal((action, "menu.pdf, adirehouse.ng", "Found 12 details"), (entry.Action, entry.Subject, entry.Detail));
        Assert.Equal(("owner-1", (string?)null, (string?)null), (entry.ActorUserId, entry.AgentId, entry.AgentName));
        Assert.True(AuditActions.Areas.Contains("knowledge"));
    }

    [Fact]
    public void A_channel_import_is_yaras()
    {
        AuditImport entry = AgentActivity.ToImport(Read(Event("knowledge.ingestion_completed", Yara, "Instagram, Website", "Found nothing new", inChat: false)), null)!;

        Assert.Equal(((string?)null, (string?)null), (entry.ActorUserId, entry.AgentName));
    }

    [Fact]
    public async Task A_person_is_logged_by_name_and_one_unknown_here_as_yara()
    {
        MemoryAuditStore store = new();
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        ApplicationUser owner = new() { Id = "owner-1", FirstName = "Ada", LastName = "Obi", Email = "ada@example.com" };
        users.Setup(u => u.FindByIdAsync("owner-1")).ReturnsAsync(owner);
        Mock<IWorkspaceRepository> workspaces = new();
        workspaces.Setup(w => w.GetByIdAsync(Ws)).ReturnsAsync(new Workspace { Id = Ws, OwnerId = "owner-1", Name = "Adire House" });
        Mock<ITeamRepository> team = new();
        team.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        AuditTrail trail = new(store, users.Object, team.Object, workspaces.Object, new FakeClient(), new ManualClock(),
            Mock.Of<global::Parrot.Application.Logging.IAppLogger<AuditTrail>>());

        await trail.RecordImportedAsync(AgentActivity.ToImport(Read(Event("knowledge.suggestion_approved", Owner, "Delivery", "Approved a detail", inChat: false)), null)!);
        await trail.RecordImportedAsync(AgentActivity.ToImport(Read(Event("knowledge.suggestion_rejected",
            """{ "kind": "person", "id": "someone-gone" }""", "Delivery", "Rejected a detail", inChat: false, id: "3b4e28ba-2fa1-4c2d-8b3e-6f9e1c2a7d10")), null)!);

        Assert.Equal((AuditActorKinds.Person, "owner-1", AuditTrail.NameOf(owner), "/dashboard/knowledge"),
            (store.Events[0].ActorKind, store.Events[0].ActorId, store.Events[0].ActorName, store.Events[0].Link));
        Assert.Null(store.Events[1].ActorId);
    }

    [Fact]
    public void The_log_reads_knowledge_events_as_sentences()
    {
        static string Say(string action, string? subject, string? detail) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "owner-1", "Ada Obi"), action, subject, detail));

        Assert.Equal("Learned from menu.pdf: Found 12 details", Say("knowledge.ingestion_completed", "menu.pdf", "Found 12 details"));
        Assert.Equal("Had trouble learning from Voice note: It couldn't be processed", Say("knowledge.ingestion_failed", "Voice note", "It couldn't be processed"));
        Assert.Equal("Edited and approved a detail about Delivery", Say("knowledge.suggestion_approved", "Delivery", "Edited and approved a detail"));
        Assert.Equal("Rejected a detail about Prices and offers", Say("knowledge.suggestion_rejected", "Prices and offers", null));
        Assert.Equal("Published 5 details about Opening hours", Say("knowledge.suggestion_published", "Opening hours", "Published 5 details"));
        Assert.Equal((ActivityArea.Knowledge, "knowledge", "Knowledge"),
            (ActivityWords.AreaOf("knowledge.ingestion_failed"), ActivityWords.AreaKey(ActivityArea.Knowledge), ActivityWords.AreaName(ActivityArea.Knowledge)));
        Assert.Contains(ActivityArea.Knowledge, ActivityWords.Areas);
        Assert.Equal("Open Knowledge", ActivityTime.LinkLabel("/dashboard/knowledge"));
    }
}
