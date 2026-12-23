using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Agents;
using Parrot.Application.Conversations;
using Parrot.Application.Models;
using Parrot.Application.Tasks;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Services.Tasks;

// TaskService over in-memory fakes: what a task may name, who sees it, who can be
// given it, and that every change leaves an entry in its history.
public sealed class TaskServiceTests
{
    private const string Owner = "owner";
    private const string Ws = "ws-1";

    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeWorkTaskRepository _tasks = new();
    private readonly Mock<UserManager<ApplicationUser>> _users =
        new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
    private readonly TaskService _service;
    private readonly Guid _whatsApp;
    private readonly Guid _instagram;

    public TaskServiceTests()
    {
        _workspaces.Seed(Ws, Owner);
        _workspaces.Seed("ws-2", Owner);
        _whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);
        _instagram = _connections.Add(Ws, MessagingPlatform.Instagram);
        User(Owner, "Ngozi", "Eze");
        _users.Setup(u => u.FindByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => _people.GetValueOrDefault(id));

        _service = new TaskService(_tasks, new FakeTaskQuestionRepository(_tasks), _workspaces, _team, TeamFixture.Access(_workspaces, _team, _connections),
            _connections, _users.Object, TimeProvider.System);
    }

    private readonly Dictionary<string, ApplicationUser> _people = [];

    private void User(string id, string first, string? last = null) =>
        _people[id] = new ApplicationUser { Id = id, FirstName = first, LastName = last, Email = $"{id}@example.com" };

    private static SaveTaskRequest Draft(string title = "Send Kemi a quote", TaskCustomerDto? customer = null, List<WorkTaskLine>? lines = null, decimal? total = null) =>
        new("Quote", title, Customer: customer, Lines: lines, Total: total);

    private TaskCustomerDto OnWhatsApp(string sender = "2348012345678") => new("Kemi", null, null, _whatsApp, sender);

    [Fact]
    public async Task Create_NumbersTasksInTheWorkspace_AndRecordsWhoAddedIt()
    {
        TaskResponse first = await _service.CreateAsync(Ws, Owner, null, Draft(), default);
        TaskResponse second = await _service.CreateAsync(Ws, Owner, null, Draft("Call Tunde back"), default);

        Assert.Equal(1, first.Number);
        Assert.Equal(2, second.Number);
        Assert.Equal("Ngozi Eze", first.RaisedBy);
        Assert.False(first.RaisedByAgent);
        TaskEventResponse added = Assert.Single(first.History);
        Assert.Equal(WorkTaskActions.Added, added.Action);
        Assert.Equal(Owner, added.WhoId);
    }

    [Fact]
    public async Task Create_ForAConversation_TakesTheChannelFromItsConnection()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(customer: OnWhatsApp()), default);

        Assert.Equal("whatsapp", task.Customer!.Channel);
        Assert.Equal(_whatsApp, task.Customer.ConnectionId);
        Assert.Equal("2348012345678", task.Customer.Sender);
    }

    [Fact]
    public async Task Create_ForAnotherWorkspacesConversation_IsNotFound()
    {
        Guid elsewhere = _connections.Add("ws-2", MessagingPlatform.WhatsApp);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.CreateAsync(Ws, Owner, null, Draft(customer: new TaskCustomerDto("Kemi", null, null, elsewhere, "234")), default));
    }

    [Fact]
    public async Task Create_ForAConversationOutsideThePersonsChannels_IsNotFound()
    {
        HashSet<Guid> instagramOnly = [_instagram];

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.CreateAsync(Ws, Owner, instagramOnly, Draft(customer: OnWhatsApp()), default));
    }

    [Fact]
    public async Task Create_WithPricedLines_TotalsThemWhateverAmountWasTyped()
    {
        List<WorkTaskLine> lines = [new("Jollof tray", 2, 15000m), new("Delivery", 1, 2500m, Charge: true), new("Napkins", 3)];

        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(lines: lines, total: 1m), default);

        Assert.Equal(32500m, task.Total);
        Assert.Equal(3, task.Lines.Count);
    }

    [Fact]
    public async Task Create_WithoutPrices_KeepsTheTypedAmount()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(lines: [new("Cake", 1)], total: 40000m), default);

        Assert.Equal(40000m, task.Total);
    }

    [Theory]
    [InlineData("Quote", "  ")]
    [InlineData("Lunch", "Send Kemi a quote")]
    public async Task Create_WithoutATitleOrWithAnUnknownKind_IsRefused(string kind, string title)
    {
        await Assert.ThrowsAsync<ValidationException>(() =>
            _service.CreateAsync(Ws, Owner, null, new SaveTaskRequest(kind, title), default));
        Assert.Empty(_tasks.Rows);
    }

    [Fact]
    public async Task List_ForAChannelLimitedMember_KeepsTheirChannelsAndWalkIns()
    {
        await _service.CreateAsync(Ws, Owner, null, Draft("On WhatsApp", OnWhatsApp()), default);
        await _service.CreateAsync(Ws, Owner, null, Draft("On Instagram", new TaskCustomerDto("Bisi", null, null, _instagram, "ig-1")), default);
        await _service.CreateAsync(Ws, Owner, null, Draft("Walk-in", new TaskCustomerDto("Femi", null, "0803", null, null)), default);

        List<TaskResponse> seen = await _service.ListAsync(Ws, new HashSet<Guid> { _instagram }, default);

        Assert.Equal(["On Instagram", "Walk-in"], seen.Select(t => t.Title).Order());
    }

    [Fact]
    public async Task Change_OutsideThePersonsChannels_IsNotFound_AndChangesNothing()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(customer: OnWhatsApp()), default);

        await Assert.ThrowsAsync<NotFoundException>(() =>
            _service.SetStateAsync(Ws, Owner, new HashSet<Guid> { _instagram }, task.Number, "Done", default));
        Assert.Equal(WorkTaskState.Open, _tasks.Rows.Single().State);
    }

    [Fact]
    public async Task SetState_Done_ClosesIt_AndSayingItAgainAddsNothing()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);

        TaskResponse done = await _service.SetStateAsync(Ws, Owner, null, task.Number, "done", default);
        TaskResponse again = await _service.SetStateAsync(Ws, Owner, null, task.Number, "Done", default);

        Assert.Equal("Done", done.State);
        Assert.NotNull(_tasks.Rows.Single().ClosedAt);
        Assert.Equal(2, again.History.Count);
        Assert.Equal(WorkTaskActions.State, again.History[0].Action);
        Assert.Equal("Done", again.History[0].Value);
    }

    [Fact]
    public async Task SetState_OpenedAgain_ClearsWhenItClosed()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);
        await _service.SetStateAsync(Ws, Owner, null, task.Number, "Cancelled", default);

        await _service.SetStateAsync(Ws, Owner, null, task.Number, "Open", default);

        Assert.Null(_tasks.Rows.Single().ClosedAt);
    }

    [Fact]
    public async Task Create_StartsAtItsTypesFirstStatus()
    {
        TaskResponse quote = await _service.CreateAsync(Ws, Owner, null, Draft(), default);
        TaskResponse order = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Order" }, default);

        Assert.Equal(("Open", "To prepare", "Open"), (quote.Stage, quote.StageLabel, quote.State));
        Assert.Equal(("Open", "New"), (order.Stage, order.StageLabel));
    }

    [Fact]
    public async Task SetState_ToAnOrdersStep_MovesItIntoInProgress_AndRecordsTheStep()
    {
        TaskResponse order = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Order" }, default);

        TaskResponse onItsWay = await _service.SetStateAsync(Ws, Owner, null, order.Number, "onitsway", default);
        TaskResponse waiting = await _service.SetStateAsync(Ws, Owner, null, order.Number, "Waiting", default);

        Assert.Equal(("OnItsWay", "On its way", "InProgress"), (onItsWay.Stage, onItsWay.StageLabel, onItsWay.State));
        Assert.Equal(("Waiting", "Waiting on customer"), (waiting.Stage, waiting.StageLabel));
        Assert.Equal(["Waiting", "OnItsWay"], waiting.History.Where(e => e.Action == WorkTaskActions.State).Select(e => e.Value));
    }

    [Theory]
    [InlineData("Quote", "OnItsWay")]
    [InlineData("Quote", "InProgress")]
    [InlineData("Order", "Confirmed")]
    [InlineData("CallBack", "InProgress")]
    [InlineData("Quote", "Expired")]
    public async Task SetState_ToAStatusItsTypeDoesntOffer_IsRefused_AndChangesNothing(string kind, string status)
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = kind }, default);

        await Assert.ThrowsAsync<ValidationException>(() => _service.SetStateAsync(Ws, Owner, null, task.Number, status, default));

        Assert.Equal("Open", _tasks.Rows.Single().Stage);
    }

    [Fact]
    public async Task SetState_ClosedAgain_KeepsWhenItFirstClosed()
    {
        TaskResponse order = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Order" }, default);
        await _service.SetStateAsync(Ws, Owner, null, order.Number, "Cancelled", default);
        DateTime? closed = _tasks.Rows.Single().ClosedAt;

        TaskResponse delivered = await _service.SetStateAsync(Ws, Owner, null, order.Number, "Done", default);

        Assert.Equal(("Done", "Delivered"), (delivered.Stage, delivered.StageLabel));
        Assert.Equal(closed, _tasks.Rows.Single().ClosedAt);
    }

    [Theory]
    [InlineData(null, WorkTaskState.Waiting, "Waiting", "Couldn't reach")]
    [InlineData("NoAnswer", WorkTaskState.Waiting, "Waiting", "Couldn't reach")]
    [InlineData("Unreachable", WorkTaskState.Cancelled, "Cancelled", "Cancelled")]
    [InlineData("Scheduled", WorkTaskState.InProgress, "Open", "To call")]
    public async Task ATaskSavedBeforeOrUnderTheEarlierList_ReadsAsItsTypesStatusForItsState(string? saved, WorkTaskState state, string code, string label)
    {
        await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "CallBack" }, default);
        WorkTask row = _tasks.Rows.Single();
        (row.Stage, row.State) = (saved, state);

        TaskResponse read = (await _service.ListAsync(Ws, null, default)).Single();

        Assert.Equal((code, label), (read.Stage, read.StageLabel));
    }

    [Fact]
    public async Task Edit_ToAnotherType_KeepsTheStatusIfItHasIt_ElseTakesItsFirstInTheSameState()
    {
        TaskResponse booking = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Booking" }, default);
        await _service.SetStateAsync(Ws, Owner, null, booking.Number, "Confirmed", default);

        TaskResponse issue = await _service.EditAsync(Ws, Owner, null, booking.Number, Draft() with { Kind = "Issue" }, default);
        TaskResponse quote = await _service.EditAsync(Ws, Owner, null, booking.Number, Draft() with { Kind = "Quote" }, default);

        Assert.Equal(("InProgress", "InProgress"), (issue.Stage, issue.State));
        Assert.Equal(("Open", "Open"), (quote.Stage, quote.State));
    }

    [Theory]
    [InlineData("Confirmed", "Confirmed")]
    [InlineData("Waiting", "Waiting")]
    [InlineData("NotAStatus", "Open")]
    [InlineData("Done", "Open")]
    [InlineData(null, "Open")]
    public async Task Raise_StartsWhereTheAgentSays_IfItsTheTypesAndStillOpen(string? stage, string expected)
    {
        TaskResponse task = await _service.RaiseAsync(Ws, new RaiseTaskRequest("agt_kora", "Booking", "Braids on Friday", _whatsApp, "234", Stage: stage), default);

        Assert.Equal(expected, task.Stage);
        Assert.Null(_tasks.Rows.Single().ClosedAt);
    }

    [Fact]
    public async Task Raise_ABookingTheAgentConfirmed_SaysItWentInTheCalendar()
    {
        TaskResponse confirmed = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Braids", _whatsApp, "234", Stage: "Confirmed", AgentName: "Kora"), default);
        TaskResponse asked = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Nails", _whatsApp, "234", AgentName: "Kora"), default);

        Assert.Contains(confirmed.History, e => e.Action == WorkTaskActions.Booked && e.Who == "Kora");
        Assert.DoesNotContain(asked.History, e => e.Action == WorkTaskActions.Booked);
    }

    [Fact]
    public async Task Raise_WithAPayment_CarriesIt()
    {
        Guid orderId = Guid.NewGuid();
        WorkTaskPayment payment = new(WorkTaskPaymentState.ToCheck, 32_000m, "NGN", DateTime.UtcNow, "prt_1", "txn_1", orderId, "₦5,000 short.");

        TaskResponse task = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Payment to check", _whatsApp, "234"), default, payment);

        Assert.Equal(new TaskPaymentResponse("ToCheck", 32_000m, "NGN", payment.PaidAt, "prt_1", "txn_1", orderId, "₦5,000 short."), task.Payment);
    }

    [Fact]
    public async Task ForCustomer_IsTheirOpenTasksAndRecentlyClosedOnes_InWordsForTheAgent()
    {
        TaskResponse order = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "2 totes", _whatsApp, "234",
            Lines: [new WorkTaskLine("Sand Tote", 2, 18_500m, "Initials VO"), new WorkTaskLine("Delivery", 1, 2_500m, Charge: true)]), default);
        await _service.SetStateAsync(Ws, Owner, null, order.Number, "OnItsWay", default);
        TaskResponse old = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Issue", "Refund", _whatsApp, "234"), default);
        await _service.SetStateAsync(Ws, Owner, null, old.Number, "Done", default);
        _tasks.Rows.Single(t => t.Number == old.Number).ClosedAt = DateTime.UtcNow.AddDays(-31);
        await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Someone else's", _whatsApp, "999"), default);

        CustomerTasksView view = await _service.ForCustomerAsync(Ws, _whatsApp, "234", default);

        CustomerTaskView only = Assert.Single(view.Tasks);
        Assert.Equal((1, "order", "in_progress"), (only.Number, only.Type, only.Phase));
        Assert.Equal("OnItsWay", only.Status.Code);
        Assert.Contains("on its way", only.Status.ForTheCustomer);
        Assert.Equal([new CustomerTaskItemView("Sand Tote", 2, "Initials VO")], only.Items);
        Assert.Contains("never guess", view.ForTheAgent);
        Assert.Equal(_tasks.Rows.Single(t => t.Number == order.Number).History.Last().At, only.StatusSince);
        Assert.Equal("not_tracked", only.Payment!.State);
        Assert.Equal((null, null), (only.OrderId, only.Reference));
        Assert.Null(only.Payment.Amount);
    }

    [Fact]
    public async Task ForCustomer_ASentQuotePastItsLastDay_ReadsExpired_AndANewLastDayMakesItSentAgain()
    {
        TaskResponse quote = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Quote", "Braids", _whatsApp, "234", Total: 40_000m), default);
        await _service.SetStateAsync(Ws, Owner, null, quote.Number, "Waiting", default);
        await _service.SetValidUntilAsync(Ws, Owner, null, quote.Number, DateTime.UtcNow.AddDays(-1), default);

        CustomerTaskView expired = (await _service.ForCustomerAsync(Ws, _whatsApp, "234", default)).Tasks.Single();
        await _service.SetValidUntilAsync(Ws, Owner, null, quote.Number, DateTime.UtcNow.AddDays(7), default);
        CustomerTaskView sent = (await _service.ForCustomerAsync(Ws, _whatsApp, "234", default)).Tasks.Single();

        Assert.Equal(("Expired", true), (expired.Status.Code, expired.Status.HandOver));
        Assert.Null(expired.Payment);
        Assert.Equal(("Waiting", "Sent"), (sent.Status.Code, sent.Status.Label));
        Assert.NotNull(sent.ValidUntil);
    }

    [Fact]
    public async Task SetValidUntil_OnAnythingButAQuote_IsRefused()
    {
        TaskResponse order = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Order" }, default);

        await Assert.ThrowsAsync<ValidationException>(() => _service.SetValidUntilAsync(Ws, Owner, null, order.Number, DateTime.UtcNow, default));
    }

    [Fact]
    public async Task ForCustomer_PastItsDueAndNotFinished_IsLate_ButAFinishedOneIsNot()
    {
        DateTime yesterday = DateTime.UtcNow.AddDays(-1);
        TaskResponse late = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Late", _whatsApp, "234", DueAt: yesterday, DueHasTime: true), default);
        TaskResponse done = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Done", _whatsApp, "234", DueAt: yesterday, DueHasTime: true), default);
        await _service.SetStateAsync(Ws, Owner, null, done.Number, "Done", default);
        TaskResponse today = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Today", _whatsApp, "234", DueAt: DateTime.UtcNow.Date, DueHasTime: false), default);

        List<CustomerTaskView> seen = (await _service.ForCustomerAsync(Ws, _whatsApp, "234", default)).Tasks;

        Assert.True(seen.Single(t => t.Number == late.Number).IsLate);
        Assert.False(seen.Single(t => t.Number == done.Number).IsLate);
        Assert.False(seen.Single(t => t.Number == today.Number).IsLate);
    }

    [Fact]
    public async Task PayOnDelivery_IsSetByTheTeam_ThenCollected_AndTheAgentIsToldEachInTurn()
    {
        TaskResponse order = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Jollof", _whatsApp, "234", Total: 17_500m), default);

        TaskResponse owed = await _service.SetPaymentAsync(Ws, Owner, null, order.Number, "PayOnDelivery", default);
        CustomerTaskPaymentView toPay = (await _service.ForCustomerAsync(Ws, _whatsApp, "234", default)).Tasks.Single().Payment!;
        TaskResponse paid = await _service.SetPaymentAsync(Ws, Owner, null, order.Number, "Collected", default);
        CustomerTaskPaymentView collected = (await _service.ForCustomerAsync(Ws, _whatsApp, "234", default)).Tasks.Single().Payment!;

        Assert.Equal(("PayOnDelivery", 17_500m), (owed.Payment!.State, owed.Payment.Amount));
        Assert.Equal(("pay_on_delivery", 17_500m), (toPay.State, toPay.Amount));
        Assert.Contains("Never say it's been paid", toPay.ForTheCustomer);
        Assert.Equal(("Collected", "Ngozi Eze"), (paid.Payment!.State, paid.Payment.CollectedBy));
        Assert.NotNull(paid.Payment.PaidAt);
        Assert.Equal("paid_on_delivery", collected.State);
        Assert.Equal(["Collected", "PayOnDelivery"], paid.History.Where(e => e.Action == WorkTaskActions.Payment).Select(e => e.Value));
    }

    [Fact]
    public async Task PayOnDelivery_IsRefused_OverTheWalletsPayment_OnAnythingButAnOrderOrBooking_AndCollectedFirst()
    {
        WorkTaskPayment wallet = new(WorkTaskPaymentState.Paid, 10m, "NGN", DateTime.UtcNow, "prt_1", "txn_1", Guid.NewGuid());
        TaskResponse paid = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Paid", _whatsApp, "234"), default, wallet);
        TaskResponse issue = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Issue" }, default);
        TaskResponse order = await _service.CreateAsync(Ws, Owner, null, Draft() with { Kind = "Order" }, default);

        await Assert.ThrowsAsync<ValidationException>(() => _service.SetPaymentAsync(Ws, Owner, null, paid.Number, null, default));
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetPaymentAsync(Ws, Owner, null, issue.Number, "PayOnDelivery", default));
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetPaymentAsync(Ws, Owner, null, order.Number, "Collected", default));
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetPaymentAsync(Ws, Owner, null, order.Number, "Paid", default));
        Assert.Equal(wallet, _tasks.Rows.Single(t => t.Number == paid.Number).Payment);
    }

    [Fact]
    public async Task PaysOnTheDay_PastItsAppointmentUnmarked_GetsOneReminder_AndCollectedAnswersIt()
    {
        DateTime threeHoursAgo = DateTime.UtcNow.AddHours(-3);
        TaskResponse past = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Braids", _whatsApp, "234", Total: 20_000m, DueAt: threeHoursAgo, DueHasTime: true), default);
        TaskResponse soon = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Nails", _whatsApp, "234", Total: 8_000m, DueAt: DateTime.UtcNow.AddHours(-1), DueHasTime: true), default);
        TaskResponse untracked = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Wig", _whatsApp, "234", Total: 5_000m, DueAt: threeHoursAgo, DueHasTime: true), default);
        await _service.SetPaymentAsync(Ws, Owner, null, past.Number, "PayOnDelivery", default);
        await _service.SetPaymentAsync(Ws, Owner, null, soon.Number, "PayOnDelivery", default);

        Assert.Equal(1, await _service.RemindUncollectedAsync(default));
        Assert.Equal(0, await _service.RemindUncollectedAsync(default));

        WorkTask reminded = _tasks.Rows.Single(t => t.Number == past.Number);
        Assert.NotNull(reminded.Payment!.CollectRemindedAt);
        Assert.Contains(reminded.History, e => e.Action == WorkTaskActions.Payment && e.Value == WorkTaskActions.CollectReminder);
        Assert.Null(_tasks.Rows.Single(t => t.Number == soon.Number).Payment!.CollectRemindedAt);
        Assert.Null(_tasks.Rows.Single(t => t.Number == untracked.Number).Payment);

        TaskResponse collected = await _service.SetPaymentAsync(Ws, Owner, null, past.Number, "Collected", default);
        Assert.Equal("Collected", collected.Payment!.State);
    }

    [Fact]
    public async Task A_paid_deposit_raises_its_task_with_the_rest_and_the_rest_updates_that_same_task()
    {
        global::Parrot.Application.Payments.TaskPaymentNotifier notifier = new(_service);
        Guid depositId = Guid.NewGuid();
        DateTime due = DateTime.UtcNow.AddDays(5);
        PaymentOrder deposit = new()
        {
            Id = depositId, WorkspaceId = Ws, ConnectionId = _whatsApp, CustomerSender = "234", Reference = "prt_dep", IdempotencyKey = "k1", Currency = "NGN",
            Provider = "accelerate", Status = PaymentOrderStatus.Paid, Instalment = PaymentInstalment.Deposit, TotalMinor = 500_000, AgreedTotalMinor = 2_000_000,
            PaidMinor = 500_000, PaidAt = DateTime.UtcNow, RestDaysBefore = 0, RestDueAt = due,
            Lines = [new PaymentOrderLine(Guid.NewGuid(), null, "Box braids", null, 1, 2_000_000, 2_000_000, DepositUnitMinor: 500_000)],
        };

        await notifier.PaidAsync(deposit, default);
        WorkTask task = Assert.Single(_tasks.Rows);
        Assert.StartsWith("Deposit paid: ", task.Title);
        Assert.Equal((5_000m, (decimal?)15_000m, (DateTime?)due, 20_000m), (task.Payment!.Amount, task.Payment.Rest, task.Payment.RestDueAt, task.Total!.Value));

        DateTime asked = DateTime.UtcNow;
        await notifier.RestRequestedAsync(deposit, asked, default);
        Assert.Equal(asked, _tasks.Rows.Single().Payment!.RestRequestedAt);

        PaymentOrder rest = new()
        {
            WorkspaceId = Ws, ConnectionId = _whatsApp, CustomerSender = "234", Reference = "prt_rest", IdempotencyKey = "k2", Currency = "NGN", Provider = "accelerate",
            Status = PaymentOrderStatus.Paid, Instalment = PaymentInstalment.Rest, ParentOrderId = depositId, TotalMinor = 1_500_000, PaidMinor = 1_500_000,
            PaidAt = DateTime.UtcNow, Lines = deposit.Lines,
        };
        await notifier.PaidAsync(rest, default);

        WorkTask after = Assert.Single(_tasks.Rows);
        Assert.Equal((20_000m, (decimal?)0m), (after.Payment!.Amount, after.Payment.Rest));
        Assert.Equal([WorkTaskActions.RestRequested, WorkTaskActions.RestPaid], after.History.Where(e => e.Action == WorkTaskActions.Payment).OrderBy(e => e.At).Select(e => e.Value));
    }

    [Fact]
    public async Task AgentNote_OnTheCustomersOwnTask_IsKeptForTheTeam_ButAnyoneElsesIsNotFound()
    {
        TaskResponse theirs = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "CallBack", "Call Kemi", _whatsApp, "234"), default);
        TaskResponse other = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "CallBack", "Call Tunde", _whatsApp, "999"), default);

        TaskResponse noted = await _service.AgentNoteAsync(Ws, _whatsApp, "234", theirs.Number, "  Call after 3pm.  ", "agt_kora", "Kora", default);

        Assert.Equal((WorkTaskActions.Note, "Kora", "Call after 3pm."), (noted.History[0].Action, noted.History[0].Who, noted.History[0].Note));
        await Assert.ThrowsAsync<NotFoundException>(() => _service.AgentNoteAsync(Ws, _whatsApp, "234", other.Number, "Hi", null, null, default));
        await Assert.ThrowsAsync<NotFoundException>(() => _service.AgentNoteAsync("ws-2", _whatsApp, "234", theirs.Number, "Hi", null, null, default));
        await Assert.ThrowsAsync<ValidationException>(() => _service.AgentNoteAsync(Ws, _whatsApp, "234", theirs.Number, " ", null, null, default));
    }

    [Fact]
    public async Task ForCustomer_ByOrderId_IsThatOrdersTask_EvenLongClosed_ByIdOrReference()
    {
        Guid orderId = Guid.NewGuid();
        WorkTaskPayment paid = new(WorkTaskPaymentState.Paid, 37_000m, "NGN", DateTime.UtcNow, "prt_abc", "txn_1", orderId);
        TaskResponse order = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Totes", _whatsApp, "234"), default, paid);
        await _service.SetStateAsync(Ws, Owner, null, order.Number, "Done", default);
        _tasks.Rows.Single(t => t.Number == order.Number).ClosedAt = DateTime.UtcNow.AddDays(-90);
        await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Booking", "Braids", _whatsApp, "234"), default);

        CustomerTasksView byId = await _service.ForCustomerAsync(Ws, _whatsApp, "234", default, orderId.ToString());
        CustomerTasksView byReference = await _service.ForCustomerAsync(Ws, _whatsApp, "234", default, "prt_abc");

        Assert.Equal(order.Number, Assert.Single(byId.Tasks).Number);
        Assert.Equal((orderId, "prt_abc"), (byId.Tasks[0].OrderId, byId.Tasks[0].Reference));
        Assert.Equal("Delivered", byId.Tasks[0].Status.Label);
        Assert.Equal(order.Number, Assert.Single(byReference.Tasks).Number);
    }

    [Fact]
    public async Task ForCustomer_ByAnOrderThatsAnotherCustomersOrNotPaid_FindsNothing_AndSaysToCheckThePayment()
    {
        Guid orderId = Guid.NewGuid();
        WorkTaskPayment paid = new(WorkTaskPaymentState.Paid, 10m, "NGN", DateTime.UtcNow, "prt_x", "txn_1", orderId);
        await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Theirs", _whatsApp, "999"), default, paid);

        CustomerTasksView other = await _service.ForCustomerAsync(Ws, _whatsApp, "234", default, orderId.ToString());
        CustomerTasksView unpaid = await _service.ForCustomerAsync(Ws, _whatsApp, "234", default, Guid.NewGuid().ToString());

        Assert.Empty(other.Tasks);
        Assert.Empty(unpaid.Tasks);
        Assert.Contains("get_payment_status", other.ForTheAgent);
        await Assert.ThrowsAsync<ValidationException>(() => _service.ForCustomerAsync(Ws, _whatsApp, "234", default, "order-12"));
    }

    [Fact]
    public async Task ForCustomer_InAnotherWorkspace_FindsNothing()
    {
        await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "2 totes", _whatsApp, "234"), default);

        CustomerTasksView view = await _service.ForCustomerAsync("ws-2", _whatsApp, "234", default);

        Assert.Empty(view.Tasks);
    }

    [Fact]
    public void EveryType_HasStatusesInEveryClosedWay_AndUniqueCodes()
    {
        foreach (WorkTaskKind kind in Enum.GetValues<WorkTaskKind>())
        {
            IReadOnlyList<WorkTaskStage> stages = WorkTaskStages.For(kind);
            Assert.Equal(WorkTaskState.Open, stages[0].State);
            Assert.Contains(stages, s => s.State == WorkTaskState.Done);
            Assert.Contains(stages, s => s.State == WorkTaskState.Cancelled);
            Assert.Equal(stages.Count, stages.Select(s => s.Code).Distinct().Count());
            Assert.All(stages, s => Assert.True(s.Code.Length <= WorkTaskStages.MaxCode && s.Meaning.Length > 0 && s.ForCustomer.Length > 0));
            Assert.All(stages.Where(s => s.Under is not null), s => Assert.Contains(stages, p => p.Code == s.Under));
        }
    }

    [Fact]
    public async Task Change_ToATaskThatIsNotThere_IsNotFound()
    {
        await Assert.ThrowsAsync<NotFoundException>(() => _service.SetUrgentAsync(Ws, Owner, null, 41, true, default));
    }

    [Fact]
    public async Task Team_IsTheOwner_AndTheMembersWhoWorkConversationsHere()
    {
        User("ada", "Ada");
        User("ben", "Ben");
        User("cy", "Cy");
        User("dee", "Dee");
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "ben", null, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "cy", Ws, WorkspaceRoles.Analyst);
        _team.Grant(Owner, "dee", "ws-2", WorkspaceRoles.ConversationManager);

        TaskTeamResponse team = await _service.TeamAsync(Ws, "ada", default);

        Assert.Equal([Owner, "ada", "ben"], team.People.Select(p => p.Id));
        Assert.Equal(new TaskPersonResponse("ada", "Ada"), team.Me);
    }

    [Fact]
    public async Task Assign_ToSomeoneWhoCannotWorkTasks_IsRefused()
    {
        User("cy", "Cy");
        _team.Grant(Owner, "cy", Ws, WorkspaceRoles.Analyst);
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);

        await Assert.ThrowsAsync<ValidationException>(() => _service.AssignAsync(Ws, Owner, null, task.Number, "cy", default));
    }

    [Fact]
    public async Task Assign_RecordsWhoItWentTo_AndUnassignRecordsThatToo()
    {
        User("ada", "Ada", "Obi");
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);

        TaskResponse given = await _service.AssignAsync(Ws, Owner, null, task.Number, "ada", default);
        TaskResponse taken = await _service.AssignAsync(Ws, Owner, null, task.Number, null, default);

        Assert.Equal(new TaskPersonResponse("ada", "Ada Obi"), given.Assignee);
        Assert.Equal(WorkTaskActions.Assigned, given.History[0].Action);
        Assert.Equal("ada", given.History[0].TargetId);
        Assert.Null(taken.Assignee);
        Assert.Equal(WorkTaskActions.Unassigned, taken.History[0].Action);
    }

    [Fact]
    public async Task PostNote_KeepsItInTheHistory_AndAnEmptyOneIsRefused()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);

        await Assert.ThrowsAsync<ValidationException>(() => _service.PostNoteAsync(Ws, Owner, null, task.Number, "   ", default));
        TaskResponse noted = await _service.PostNoteAsync(Ws, Owner, null, task.Number, " Called her, she'll pay Friday ", default);

        Assert.Equal(WorkTaskActions.Note, noted.History[0].Action);
        Assert.Equal("Called her, she'll pay Friday", noted.History[0].Note);
    }

    [Fact]
    public async Task SetDue_WithoutADay_DropsTheTimeToo()
    {
        TaskResponse task = await _service.CreateAsync(Ws, Owner, null, Draft(), default);
        await _service.SetDueAsync(Ws, Owner, null, task.Number, new DateTime(2026, 11, 2, 17, 0, 0, DateTimeKind.Utc), true, default);

        TaskResponse cleared = await _service.SetDueAsync(Ws, Owner, null, task.Number, null, true, default);

        Assert.Null(cleared.DueAt);
        Assert.False(cleared.DueHasTime);
        Assert.Equal("cleared", cleared.History[0].Value);
    }

    [Fact]
    public async Task Raise_ByAnOmniAgent_SaysWhoRaisedItAndForWhom()
    {
        TaskResponse task = await _service.RaiseAsync(Ws, new RaiseTaskRequest("agt_kora", "Order", "Confirm Kemi's order", _whatsApp, "234",
            CustomerName: "Kemi's Kitchen", RaisedInMessageId: "wamid.1", AgentName: "Kora"), default);

        Assert.True(task.RaisedByAgent);
        Assert.Equal("Kora", task.RaisedBy);
        Assert.Equal("agt_kora", task.RaisedById);
        Assert.Equal("wamid.1", task.RaisedInMessageId);
        TaskEventResponse raised = Assert.Single(task.History);
        Assert.Equal(WorkTaskActions.Raised, raised.Action);
        Assert.Equal("Kemi's Kitchen", raised.Value);
    }

    [Fact]
    public async Task Raise_WithNoAgentName_IsRaisedByTheAiAgent()
    {
        TaskResponse task = await _service.RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Confirm", _whatsApp, "234"), default);

        Assert.True(task.RaisedByAgent);
        Assert.Equal(TaskService.AgentFallbackName, task.RaisedBy);
        Assert.Null(task.RaisedById);
    }

    private TaskService WithAgents(FakeTaskAgentDirectory directory) =>
        new(_tasks, new FakeTaskQuestionRepository(_tasks), _workspaces, _team, TeamFixture.Access(_workspaces, _team, _connections), _connections, _users.Object, TimeProvider.System, directory);

    [Fact]
    public async Task Raise_WithOnlyTheAgentsId_IsNamedFromTheAiService()
    {
        FakeTaskAgentDirectory directory = new() { ById = { ["agt_kora"] = "Kora" } };

        TaskResponse task = await WithAgents(directory).RaiseAsync(Ws, new RaiseTaskRequest("agt_kora", "Order", "Paid: 1 x A cup", _whatsApp, "234"), default);

        Assert.Equal(("Kora", "agt_kora"), (task.RaisedBy, task.RaisedById));
        Assert.Equal("Kora", Assert.Single(task.History).Who);
    }

    [Fact]
    public async Task Raise_WithNoAgent_IsPutDownToTheOneAgentOnTheConversationsChannel()
    {
        FakeTaskAgentDirectory directory = new() { ByConnection = { [_whatsApp] = new ConversationAgentRef("agt_ada", "Ada") } };

        TaskResponse task = await WithAgents(directory).RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Confirm", _whatsApp, "234"), default);

        Assert.Equal(("Ada", "agt_ada"), (task.RaisedBy, task.RaisedById));
    }

    [Fact]
    public async Task Raise_WithAnIdTheAiServiceDoesntKnow_KeepsTheIdAndIsNeverPutDownToAnotherAgent()
    {
        FakeTaskAgentDirectory directory = new() { ByConnection = { [_whatsApp] = new ConversationAgentRef("agt_ada", "Ada") } };

        TaskResponse task = await WithAgents(directory).RaiseAsync(Ws, new RaiseTaskRequest("agt_gone", "Order", "Confirm", _whatsApp, "234"), default);

        Assert.Equal((TaskService.AgentFallbackName, "agt_gone"), (task.RaisedBy, task.RaisedById));
    }

    [Fact]
    public async Task Raise_WithAName_IsTakenAsNamedWithoutAsking()
    {
        FakeTaskAgentDirectory directory = new() { ById = { ["agt_kora"] = "Someone else" } };

        TaskResponse task = await WithAgents(directory).RaiseAsync(Ws,
            new RaiseTaskRequest("agt_kora", "Order", "Confirm", _whatsApp, "234", AgentName: "Kora"), default);

        Assert.Equal("Kora", task.RaisedBy);
        Assert.Empty(directory.Asked);
    }

    [Fact]
    public async Task Raise_WhenTheAiServiceDoesntKnow_IsStillRaisedByTheAiAgent()
    {
        TaskResponse task = await WithAgents(new FakeTaskAgentDirectory()).RaiseAsync(Ws, new RaiseTaskRequest(null, "Order", "Confirm", _whatsApp, "234"), default);

        Assert.Equal((TaskService.AgentFallbackName, (string?)null), (task.RaisedBy, task.RaisedById));
    }

    [Fact]
    public async Task Raise_FromAnotherWorkspacesConversation_IsRefused()
    {
        Guid theirs = _connections.Add("ws-2", MessagingPlatform.WhatsApp);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            _service.RaiseAsync(Ws, new RaiseTaskRequest("agt_kora", "Order", "Confirm", theirs, "234"), default));
        Assert.Empty(await _tasks.ListAsync(Ws, null, TaskService.ClosedShown, default));
    }
}

/// <summary>Tasks in a list, numbered and changed as the database repository does.</summary>
public sealed class FakeWorkTaskRepository : IWorkTaskRepository
{
    public List<WorkTask> Rows { get; } = [];

    public Task<List<WorkTask>> ListAsync(string workspaceId, IReadOnlySet<Guid>? connections, int closedLimit, CancellationToken ct) =>
        Task.FromResult(Rows
            .Where(t => t.WorkspaceId == workspaceId)
            .Where(t => connections is null || t.ConnectionId is null || connections.Contains(t.ConnectionId.Value))
            .ToList());

    public Task<List<WorkTask>> ListForCustomerAsync(string workspaceId, Guid connectionId, string sender, DateTime closedSince, int limit, CancellationToken ct) =>
        Task.FromResult(Rows
            .Where(t => t.WorkspaceId == workspaceId && t.ConnectionId == connectionId && t.CustomerSender == sender)
            .Where(t => !t.IsClosed || t.ClosedAt >= closedSince)
            .OrderByDescending(t => t.LastActivityAt)
            .Take(limit)
            .ToList());

    public Task<WorkTask?> FindAsync(string workspaceId, int number, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(t => t.WorkspaceId == workspaceId && t.Number == number));

    public Task<List<(string WorkspaceId, int Number)>> ListUncollectedAsync(DateTime appointmentBefore, int limit, CancellationToken ct) =>
        Task.FromResult(Rows
            .Where(t => t.Kind == WorkTaskKind.Booking && t.State != WorkTaskState.Cancelled && t.DueAt < appointmentBefore
                && t.Payment is { State: WorkTaskPaymentState.PayOnDelivery, CollectRemindedAt: null })
            .OrderBy(t => t.DueAt).Take(limit).Select(t => (t.WorkspaceId, t.Number)).ToList());

    public Task AddAsync(WorkTask task, CancellationToken ct)
    {
        task.Number = Rows.Where(t => t.WorkspaceId == task.WorkspaceId).Select(t => t.Number).DefaultIfEmpty().Max() + 1;
        Rows.Add(task);
        return Task.CompletedTask;
    }

    public Task<WorkTask?> ChangeAsync(string workspaceId, int number, Func<WorkTask, WorkTaskEvent?> change, CancellationToken ct)
    {
        WorkTask? task = Rows.FirstOrDefault(t => t.WorkspaceId == workspaceId && t.Number == number);
        if (task is null) return Task.FromResult<WorkTask?>(null);
        WorkTaskEvent? entry = change(task);
        if (entry is not null) task.History.Add(entry);
        return Task.FromResult<WorkTask?>(task);
    }
}

/// <summary>Agents as the AI service would name them: by id, or the one agent on a connection.</summary>
public sealed class FakeTaskAgentDirectory : ITaskAgentDirectory
{
    public Dictionary<string, string> ById { get; } = [];

    public Dictionary<Guid, ConversationAgentRef> ByConnection { get; } = [];

    public List<(string? AgentId, Guid Connection)> Asked { get; } = [];

    public Task<ConversationAgentRef?> FindAsync(string workspaceId, string? agentId, Guid connectionId, CancellationToken ct)
    {
        Asked.Add((agentId, connectionId));
        ConversationAgentRef? found = agentId is not null
            ? ById.TryGetValue(agentId, out string? name) ? new ConversationAgentRef(agentId, name) : null
            : ByConnection.GetValueOrDefault(connectionId);
        return Task.FromResult(found);
    }
}
