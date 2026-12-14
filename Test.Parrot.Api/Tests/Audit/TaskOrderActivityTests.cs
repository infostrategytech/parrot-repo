using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Parrot.Application.Audit;
using Parrot.Application.Conversations;
using Parrot.Application.Integrations;
using Parrot.Application.Models;
using Parrot.Application.Payments;
using Parrot.Application.Tasks;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Web.Features.Settings;
using Test.Parrot.Api.Tests.Services.Auth;
using Test.Parrot.Api.Tests.Services.Payments;
using Test.Parrot.Api.Tests.Services.Tasks;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// The activity log's tasks, orders and payments: each task change is logged as it was saved, by the person or the
// agent who made it; an agent's cart and what became of it is logged with the customer and the reference.
public class TaskOrderActivityTests
{
    private const string Owner = "owner";
    private const string Ws = "ws-1";

    // ---------------------------------------------------------------- Tasks

    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeWorkTaskRepository _tasks = new();
    private readonly Dictionary<string, ApplicationUser> _people = [];
    private readonly RecordingAuditTrail _audit = new();

    private TaskService Tasks()
    {
        _workspaces.Seed(Ws, Owner);
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        users.Setup(u => u.FindByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => _people.GetValueOrDefault(id));
        _people[Owner] = new ApplicationUser { Id = Owner, FirstName = "Ngozi", LastName = "Eze" };
        _people["ada"] = new ApplicationUser { Id = "ada", FirstName = "Ada", LastName = "Obi" };
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        return new TaskService(_tasks, new FakeTaskQuestionRepository(_tasks), _workspaces, _team, TeamFixture.Access(_workspaces, _team, _connections),
            _connections, users.Object, TimeProvider.System, audit: _audit);
    }

    [Fact]
    public async Task Each_change_to_a_task_is_logged_once_as_who_made_it_naming_the_task()
    {
        TaskService service = Tasks();
        TaskResponse task = await service.CreateAsync(Ws, Owner, null, new SaveTaskRequest("Quote", "Send Kemi a quote"), default);
        int n = task.Number;

        await service.SetStateAsync(Ws, Owner, null, n, "Waiting", default);
        await service.SetUrgentAsync(Ws, Owner, null, n, true, default);
        await service.SetUrgentAsync(Ws, Owner, null, n, true, default); // nothing changed: nothing logged
        await service.AssignAsync(Ws, Owner, null, n, "ada", default);
        await service.AssignAsync(Ws, Owner, null, n, null, default);
        await service.SetDueAsync(Ws, Owner, null, n, new DateTime(2026, 12, 20, 0, 0, 0, DateTimeKind.Utc), false, default);
        await service.PostNoteAsync(Ws, Owner, null, n, "Wants it\n\nby Friday", default);
        await service.EditAsync(Ws, Owner, null, n, new SaveTaskRequest("Quote", "Send Kemi the new quote"), default);
        await service.SetStateAsync(Ws, Owner, null, n, "Done", default);

        Assert.Equal(
            [
                (AuditActions.TaskCreated, "Quote"),
                (AuditActions.TaskStatusChanged, "Sent"),
                (AuditActions.TaskPriorityChanged, "urgent"),
                (AuditActions.TaskAssigned, "Ada Obi"),
                (AuditActions.TaskUnassigned, "Ada Obi"),
                (AuditActions.TaskDueChanged, null),
                (AuditActions.TaskNoteAdded, "Wants it by Friday"),
                (AuditActions.TaskEdited, null),
                (AuditActions.TaskCompleted, "Accepted"),
            ],
            _audit.Entries.Select(e => (e.Action, e.Detail)));
        Assert.All(_audit.Entries, e => Assert.Equal((Ws, Owner), (e.WorkspaceId, e.Actor)));
        Assert.Equal("Send Kemi a quote (T-1)", _audit.Entries[0].Subject);
        Assert.Equal("Send Kemi the new quote (T-1)", _audit.Entries[^1].Subject);

        Assert.Equal(new AuditChange("Status", "To prepare", "Sent"), Assert.Single(_audit.Single(AuditActions.TaskStatusChanged).Changes!));
        Assert.Equal(new AuditChange("Due", null, "20 Dec 2026"), Assert.Single(_audit.Single(AuditActions.TaskDueChanged).Changes!));
        Assert.Equal(new AuditChange("Title", "Send Kemi a quote", "Send Kemi the new quote"), Assert.Single(_audit.Single(AuditActions.TaskEdited).Changes!));
    }

    [Fact]
    public async Task A_task_an_agent_raises_or_notes_is_logged_as_the_agent()
    {
        TaskService service = Tasks();
        Guid whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);

        TaskResponse booking = await service.RaiseAsync(Ws,
            new RaiseTaskRequest("agt_kora", "Booking", "Braids on Friday", whatsApp, "234", CustomerName: "Kemi", Stage: "Confirmed", AgentName: "Kora"), default);
        await service.AgentNoteAsync(Ws, whatsApp, "234", booking.Number, "Asked to come at 3pm", "agt_kora", "Kora", default);
        await service.SetStateAsync(Ws, Owner, null, booking.Number, "Cancelled", default);

        Assert.Equal(
            [
                ("agent", "Kora", AuditActions.TaskRaised, "Booking, confirmed in the calendar"),
                ("agent", "Kora", AuditActions.TaskNoteAdded, "Asked to come at 3pm"),
                ("workspace", Owner, AuditActions.TaskCancelled, "Cancelled"),
            ],
            _audit.Entries.Select(e => (e.Kind, e.Actor!, e.Action, e.Detail!)));
    }

    // ---------------------------------------------------------------- Orders and payments

    private readonly FakePaymentOrderRepository _orders = new();
    private readonly FakePaymentProvider _provider = new();

    private PaymentConfirmationService Payments()
    {
        global::Parrot.Application.Payments.PaymentSettings settings = new() { Accelerate = new AccelerateSettings { ClientSecret = "client-secret-from-accelerate" } };
        return new PaymentConfirmationService(_orders, new FakeStockClient(), new FakeNotifier(), _provider,
            CheckoutServiceTests.Links(settings, "a-secret-long-enough-for-hmac-sha256-signing!!"), Options.Create(settings), TimeProvider.System,
            NullLogger<PaymentConfirmationService>.Instance, activity: new OrderActivity(_audit));
    }

    private PaymentOrder Order(PaymentOrderStatus status = PaymentOrderStatus.Pending, DateTime? expires = null, string? customer = "Kemi")
    {
        PaymentOrder order = new()
        {
            WorkspaceId = Ws,
            AgentId = "agt_test",
            ConnectionId = Guid.NewGuid(),
            CustomerSender = "234801",
            CustomerName = customer,
            Reference = "prt_" + Guid.NewGuid().ToString("N")[..8],
            IdempotencyKey = Guid.NewGuid().ToString(),
            Status = status,
            Currency = "NGN",
            TotalMinor = 800_000,
            Lines = [new PaymentOrderLine(Guid.NewGuid(), null, "Quilted bag", null, 2, 400_000, 800_000)],
            Provider = "accelerate",
            PaymentUrl = "https://pay.example/x",
            ExpiresAt = expires ?? DateTime.UtcNow.AddMinutes(20),
            UpdatedAt = DateTime.UtcNow,
        };
        _orders.Orders.Add(order);
        return order;
    }

    [Fact]
    public async Task A_payment_confirmed_from_the_dashboard_is_logged_as_who_asked_and_a_wrong_amount_as_needing_a_look()
    {
        PaymentConfirmationService payments = Payments();
        PaymentOrder paid = Order();
        PaymentOrder shortPaid = Order(customer: null);
        _provider.Checks[paid.Reference] = new PaymentCheck(true, 800_000, "pay-1", "Successful");
        _provider.Checks[shortPaid.Reference] = new PaymentCheck(true, 5_000, "pay-2", "Successful");

        await payments.ConfirmAsync(Ws, paid.Id, "user-1", default);
        await payments.ConfirmAsync(Ws, shortPaid.Id, "user-1", default);

        RecordingAuditTrail.Entry received = _audit.Single(AuditActions.PaymentVerified);
        Assert.Equal(("user-1", $"Kemi ({paid.Reference})", "NGN 8,000, checked with Accelerate from the dashboard"),
            (received.Actor, received.Subject, received.Detail));
        RecordingAuditTrail.Entry look = _audit.Single(AuditActions.PaymentNeedsAttention);
        Assert.Equal($"234801 ({shortPaid.Reference})", look.Subject);
        Assert.Equal("The customer paid NGN 50.00, but the order is NGN 8,000.00.", look.Detail);
    }

    [Fact]
    public async Task Orders_that_run_out_are_logged_as_yara_saying_which_part_ran_out()
    {
        PaymentConfirmationService payments = Payments();
        PaymentOrder link = Order(PaymentOrderStatus.Pending, DateTime.UtcNow.AddMinutes(-1));
        PaymentOrder checkout = Order(PaymentOrderStatus.AwaitingCheckout, DateTime.UtcNow.AddMinutes(-1));
        PaymentOrder stuck = Order(PaymentOrderStatus.Creating);
        stuck.UpdatedAt = DateTime.UtcNow.AddHours(-1);

        await payments.ExpireDueAsync(default);

        Assert.Equal(
            [
                (AuditActions.PaymentLinkExpired, $"Kemi ({link.Reference})"),
                (AuditActions.OrderCheckoutExpired, $"Kemi ({checkout.Reference})"),
                (AuditActions.PaymentFailed, $"Kemi ({stuck.Reference})"),
            ],
            _audit.Entries.Select(e => (e.Action, e.Subject!)));
        Assert.All(_audit.Entries, e => Assert.Null(e.Actor));
        Assert.Equal("The payment link was never finished.", _audit.Single(AuditActions.PaymentFailed).Detail);
    }

    [Fact]
    public async Task A_checkout_is_logged_as_the_agent_that_sent_it_or_as_yara_when_no_agent_is_known()
    {
        Mock<ITaskAgentDirectory> agents = new();
        agents.Setup(a => a.FindAsync(Ws, "agt_test", It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ConversationAgentRef("agt_test", "Nova"));
        PaymentOrder order = Order();
        PaymentOrder anonymous = Order();
        anonymous.AgentId = null;

        await new OrderActivity(_audit, agents.Object).CreatedAsync(order);
        await new OrderActivity(_audit).CreatedAsync(anonymous);

        Assert.Equal(
            [("agent", "Nova", "NGN 8,000: 2 x Quilted bag"), ("workspace", null, "NGN 8,000: 2 x Quilted bag")],
            _audit.Entries.Select(e => (e.Kind, e.Actor, e.Detail!)));
    }

    // ---------------------------------------------------------------- Products

    [Fact]
    public void The_quick_availability_switch_and_the_whatsapp_import_read_as_their_own_entries()
    {
        JsonElement payload = JsonSerializer.SerializeToElement(new
        {
            action = "availability",
            name = "Quilted bag",
            changes = new[] { new { field = "Availability", from = "In stock", to = "Not on offer" } },
        });
        AuditImport import = CatalogActivity.ToImport(new CatalogEventMessage(Guid.NewGuid(), Owner, Guid.NewGuid(), "ada", "ItemActivity", DateTime.UtcNow, payload))!;
        Assert.Equal((AuditActions.CatalogItemAvailability, "Quilted bag"), (import.Action, import.Subject));
        Assert.Equal(new AuditChange("Availability", "In stock", "Not on offer"), Assert.Single(import.Changes!));

        Assert.Equal("3 added, 2 removed", WhatsAppCatalogueSyncService.ImportWords(3, 0, 2, 0));
        Assert.Equal("Nothing changed", WhatsAppCatalogueSyncService.ImportWords(0, 0, 0, 0));
    }

    [Fact]
    public async Task Items_brought_in_together_are_one_entry_that_counts_them_once_each()
    {
        MemoryAuditStore store = new();
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        users.Setup(u => u.FindByIdAsync("ada")).ReturnsAsync(new ApplicationUser { Id = "ada", FirstName = "Ada", LastName = "Obi" });
        Mock<ITeamRepository> grants = new();
        grants.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        AuditTrail trail = new(store, users.Object, grants.Object, new FakeWorkspaceRepository(), new FakeClient(), TimeProvider.System,
            Mock.Of<global::Parrot.Application.Logging.IAppLogger<AuditTrail>>());
        Guid import = Guid.NewGuid();
        Guid workspace = Guid.NewGuid();

        CatalogEventMessage Saved(string action, string name, Guid? importId = null) => new(Guid.NewGuid(), Owner, workspace, "ada", "ItemActivity", DateTime.UtcNow,
            JsonSerializer.SerializeToElement(new { action, name, import_id = importId ?? import, import_source = "prices.xlsx", client = "mobile" }));

        foreach (CatalogEventMessage message in new[]
        {
            Saved("added", "Quilted bag"), Saved("added", "Tote"), Saved("added", "Tote"), // the second Tote: delivered twice
            Saved("published", "Clutch"),
        })
        {
            (AuditImport entry, string name, bool added) = CatalogActivity.ToImportedItem(message)!.Value;
            await trail.RecordImportedItemAsync(entry, name, added);
        }

        AuditEvent logged = Assert.Single(store.Events);
        Assert.Equal((import, AuditActions.CatalogItemsImported, "prices.xlsx", "2 added, 1 updated", "Ada Obi", "mobile"),
            (logged.Id, logged.Action, logged.Subject, logged.Detail, logged.ActorName, logged.Client));
        Assert.Equal(
            [new AuditChange("Added", null, "Quilted bag"), new AuditChange("Added", null, "Tote"), new AuditChange("Updated", null, "Clutch")],
            AuditTrail.ToResponse(logged).Changes);

        // A save of its own, or a delete, stays an entry of its own.
        JsonElement own = JsonSerializer.SerializeToElement(new { action = "added", name = "Belt" });
        Assert.Null(CatalogActivity.ToImportedItem(new CatalogEventMessage(Guid.NewGuid(), Owner, workspace, "ada", "ItemActivity", DateTime.UtcNow, own)));
        Assert.Null(CatalogActivity.ToImportedItem(Saved("deleted", "Tote")));
    }

    // ---------------------------------------------------------------- Sentences

    [Fact]
    public void The_log_reads_the_new_types_as_sentences_in_their_areas()
    {
        static string Say(string action, string? subject = null, string? detail = null) =>
            ActivityWords.Sentence(new ActivityEvent("1", DateTime.UtcNow, new ActivityActor(ActorKind.Person, "ada", "Ada"), action, subject, detail));

        Assert.Equal("Added a task (Order): Blue bag (T-3)", Say("tasks.created", "Blue bag (T-3)", "Order"));
        Assert.Equal("Moved Blue bag (T-3) to On its way", Say("tasks.status_changed", "Blue bag (T-3)", "On its way"));
        Assert.Equal("Marked Blue bag (T-3) Delivered", Say("tasks.completed", "Blue bag (T-3)", "Delivered"));
        Assert.Equal("Gave Blue bag (T-3) to Ada Obi", Say("tasks.assigned", "Blue bag (T-3)", "Ada Obi"));
        Assert.Equal("Marked Blue bag (T-3) urgent", Say("tasks.priority_changed", "Blue bag (T-3)", "urgent"));
        Assert.Equal("Sent a checkout to Kemi (prt_1): NGN 8,000", Say("orders.created", "Kemi (prt_1)", "NGN 8,000"));
        Assert.Equal("Kemi (prt_1)'s payment link ran out unpaid", Say("orders.link_expired", "Kemi (prt_1)"));
        Assert.Equal("Received Kemi (prt_1)'s payment: NGN 8,000, confirmed by Accelerate", Say("orders.paid", "Kemi (prt_1)", "NGN 8,000, confirmed by Accelerate"));
        Assert.Equal("Booked Braids for Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)", Say("bookings.created", "Braids", "Wed 2 Dec 2026, 10:00–11:00 (Africa/Lagos)"));
        Assert.Equal("Changed whether Quilted bag is available", Say("catalog.item_availability", "Quilted bag"));
        Assert.Equal("Brought in the WhatsApp catalogue: 3 added", Say("catalog.imported", "WhatsApp catalogue", "3 added"));
        Assert.Equal("Imported items from prices.xlsx: 12 added, 2 updated", Say("catalog.items_imported", "prices.xlsx", "12 added, 2 updated"));

        Assert.Equal((ActivityArea.Tasks, ActivityArea.Orders, ActivityArea.Bookings),
            (ActivityWords.AreaOf("tasks.created"), ActivityWords.AreaOf("orders.paid"), ActivityWords.AreaOf("bookings.cancelled")));
        Assert.Equal(("tasks", "orders", "bookings"),
            (ActivityWords.AreaKey(ActivityArea.Tasks), ActivityWords.AreaKey(ActivityArea.Orders), ActivityWords.AreaKey(ActivityArea.Bookings)));
        Assert.Subset(AuditActions.Areas.ToHashSet(), new HashSet<string> { "tasks", "orders", "bookings" });
    }
}
