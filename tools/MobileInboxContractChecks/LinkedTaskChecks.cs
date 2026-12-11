using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Mobile.AppHost;
using Parrot.SharedComponents.Features.Inbox;
using Parrot.SharedComponents.Features.Tasks;

internal static class LinkedTaskChecks
{
    public static async Task RunAsync()
    {
        CheckStageWords();
        const string workspace = "task-workspace";
        var token = CancellationToken.None;
        var transport = new TaskTransport();
        using var http = new HttpClient(transport) { BaseAddress = new Uri("https://test.invalid/") };
        var session = new MobileApiSession(http);
        Task Role(string role, params string[] claims) => session.KeepAsync(new MobileApiSessionData
        { UserId = "owner", Token = "test-token", WorkspaceId = workspace, Role = role, Permissions = [.. claims] });
        await Role("Analyst", "analytics.tasks");
        var board = new ApiMobileTaskBoard(session);
        Check(board.Available && !board.CanCreate && !board.CanOpenConversation, "Task-report permission doesn't grant write or Inbox access.");
        Check(!(await board.ListAsync(workspace, token))[0].Task.CanManage, "A read-only task was marked editable.");
        await MustFail(() => board.CreateAsync(workspace, Guid.NewGuid(), new("Other", "Not allowed"), token), "can’t change");
        await MustFail(() => board.ListAsync("different-workspace", token), "current workspace");

        transport.HoldList = true;
        using (var navigatingAway = new CancellationTokenSource(TimeSpan.FromMilliseconds(50)))
        {
            try { await board.ListAsync(workspace, navigatingAway.Token); throw new Exception("Expected navigation cancellation."); }
            catch (OperationCanceledException) when (navigatingAway.IsCancellationRequested) { }
        }
        try { await board.ListAsync(workspace, token).WaitAsync(TimeSpan.FromSeconds(14)); throw new Exception("Expected a retryable task load error."); }
        catch (HttpRequestException error) when (error.Message.Contains("too long", StringComparison.Ordinal)) { }
        transport.HoldList = false;
        Check((await board.ListAsync(workspace, token)).Count == 3, "The list couldn't recover after the timeout.");

        await Role("Owner");
        var key = new InboxConversationKey(transport.Connection, "customer@example.test");
        var inbox = new ApiInboxData(session, board);
        var details = await ((IInboxCustomerData)inbox).ReadAsync(workspace, key, token);
        Check(details.CanCreateTask && details.Tasks.Count == 1 && details.Tasks[0].Id == "T-12", "Linked tasks must match connection and sender.");
        Check(!((await inbox.ReadWorkAsync(workspace, token)).Needs("owner", key)), "Regular linked tasks must not enter Needs you.");
        // Tasks read in the last minute are reused, so a second read straight away doesn't reach the API.
        Check((await ((IInboxCustomerData)inbox).ReadAsync(workspace, key, token)).Tasks.Count == 1, "Recent tasks should be reused for customer details.");
        transport.FailList = true;
        inbox = new ApiInboxData(session, new ApiMobileTaskBoard(session));
        details = await ((IInboxCustomerData)inbox).ReadAsync(workspace, key, token);
        Check(details.Email == "customer@test.invalid" && details.TasksError is not null, "Task errors shouldn't hide customer contact details.");
        transport.FailList = false;
        Check((await board.TeamAsync(workspace, token)).Any(person => person.Id == "teammate"), "Task assignment should use the eligible team.");

        var original = (await board.ListAsync(workspace, token))[0];
        var draft = new TaskDraft("Order", "Finish the order", Customer: original.Customer, DueDate: new DateOnly(2026, 12, 2));
        var createId = Guid.NewGuid();
        await board.CreateAsync(workspace, createId, draft, token);
        await board.CreateAsync(workspace, createId, draft, token);
        Check(transport.Writes.Count(write => write.Path == "/api/tasks") == 1 &&
              transport.Writes[0].Body.GetProperty("customer").GetProperty("connectionId").GetGuid() == key.ConnectionId &&
              transport.Writes[0].Body.GetProperty("customer").GetProperty("sender").GetString() == key.Sender, "Creation must preserve the linked chat and not duplicate a confirmed request.");
        await MustFail(() => board.CreateAsync(workspace, Guid.NewGuid(), draft with { Total = 15, CurrencyCode = "USD" }, token), "currency");

        var noteId = Guid.NewGuid();
        var noted = await board.AddNoteAsync(workspace, original.Task.Id, noteId, "Private handoff note", token);
        await board.AddNoteAsync(workspace, original.Task.Id, noteId, "Private handoff note", token);
        Check(noted.Task.Updates.Any(update => update.Note && update.Text == "Private handoff note") &&
              transport.Writes.Count(write => write.Path.EndsWith("/notes")) == 1, "Handoff notes must stay private and not repeat.");
        transport.Urgent = true; // An unrelated edit arrived while the handoff sheet was open.
        var moved = await board.ChangeAsync(workspace, original.Task.Id, TaskChange.From(noted.Task) with { AssigneeId = "teammate" }, token);
        Check(moved.Task.AssigneeId == "teammate" && moved.Task.Urgent && moved.Task.Status == "In progress"
            && transport.Writes.Last().Path == "/api/tasks/12/assignee" && transport.Writes.All(write => !write.Path.EndsWith("/urgent")),
            "Pass on must update only the assignee, leaving the existing task and unrelated changes alone.");
        await MustFail(() => board.ChangeAsync(workspace, original.Task.Id, TaskChange.From(original.Task) with { AssigneeId = "another" }, token), "Someone changed");
        await MustFail(() => board.EditAsync(workspace, original.Task.Id, original.Task.Revision, draft, token), "Someone changed");

        var cleared = await board.ChangeAsync(workspace, moved.Task.Id, TaskChange.From(moved.Task) with { AssigneeId = null }, token);
        Check(cleared.Task.AssigneeId is null && transport.Writes.Last().Body.GetProperty("assigneeId").ValueKind == JsonValueKind.Null,
            "Unassign must send an explicit null.");
        var waiting = await board.ChangeAsync(workspace, cleared.Task.Id, TaskChange.From(cleared.Task) with { Status = "Waiting" }, token);
        Check(transport.Writes.Last().Body.GetProperty("state").GetString() == "Waiting", "Status not sent correctly.");
        Check(waiting.Task.Updates.Any(update => update.Text == "Moved it to Waiting on customer."), "Server history didn't use the order's status wording.");
        var writesAfterWaiting = transport.Writes.Count;
        await MustFail(() => board.ChangeAsync(workspace, waiting.Task.Id, TaskChange.From(waiting.Task) with { Status = TaskStages.ReadyForPickup }, token), "Choose a task status");
        Check(!board.HasNewStates && transport.Writes.Count == writesAfterWaiting, "A legacy server was offered or sent an extended stage.");

        transport.UpdatedContract = true;
        var records = await board.ListAsync(workspace, token);
        var order = records[0];
        var booking = records[1].Task;
        var quote = records[2].Task;
        Check(board.HasNewStates && await board.ChatPaymentsAsync(workspace, token) == true, "New task support and chat payments weren't recognized.");
        Check(order.Task.Status == TaskStages.OnItsWay && booking.Status == TaskStages.Confirmed &&
            booking.Updates.Any(update => update.Text == "Added it to Google Calendar and confirmed it."),
            "The API's specific stages or calendar history were lost behind InProgress.");
        Check(quote.Status == "Waiting" && quote.ValidUntilAt is { } expires &&
            !TaskBoardWords.IsExpired(quote, DateOnly.MinValue, expires) &&
            TaskBoardWords.IsExpired(quote, DateOnly.MinValue, expires.AddSeconds(1)),
            "Expiry must use the server's exact timestamp and remain a derived label on Sent quotes.");

        var pickup = await board.ChangeAsync(workspace, order.Task.Id, TaskChange.From(order.Task) with { Status = TaskStages.ReadyForPickup }, token);
        Check(pickup.Task.Status == TaskStages.ReadyForPickup && transport.Writes.Last().Body.GetProperty("state").GetString() == TaskStages.ReadyForPickup &&
            pickup.Task.Updates.Any(update => update.Text == "Marked it ready for pickup."), "The exact extended stage wasn't saved or read back.");
        var writeCount = transport.Writes.Count;
        await MustFail(() => board.ChangeAsync(workspace, pickup.Task.Id, TaskChange.From(pickup.Task) with { Status = TaskStages.Confirmed }, token), "Choose a task status");
        Check(transport.Writes.Count == writeCount, "A booking stage was sent for an order.");

        var payOnDelivery = await board.SetPaymentAsync(workspace, order.Task.Id, new(InboxTaskPayment.PayOnDelivery, 99), token);
        Check(payOnDelivery.Task.Payment is { State: InboxTaskPayment.PayOnDelivery, Amount: 1500, CurrencyCode: "NGN" }
            && transport.Writes.Last().Path == "/api/tasks/12/payment"
            && transport.Writes.Last().Body.EnumerateObject().Single().Name == "state", "The client must send only the payment state and trust the confirmed amount.");
        var collected = await board.SetPaymentAsync(workspace, order.Task.Id, new(InboxTaskPayment.Collected, 99, CollectedBy: "Local guess"), token);
        Check(collected.Task.Payment is { State: InboxTaskPayment.Collected, CollectedBy: "Server teammate", PaidAt: not null } &&
            collected.Task.Updates.Any(update => update.Text == "Marked it paid on delivery."), "Collection must use server attribution and history.");
        transport.WalletState = InboxTaskPayment.Paid;
        Check((await board.ListAsync(workspace, token))[0].Task.Payment is
            { State: InboxTaskPayment.Paid, Amount: 42, CurrencyCode: "USD" },
            "A wallet-confirmed payment should keep its original amount and currency.");
        transport.WalletState = InboxTaskPayment.ToCheck;
        var wallet = (await board.ListAsync(workspace, token))[0].Task.Payment;
        Check(wallet is { State: InboxTaskPayment.ToCheck, CurrencyCode: "USD", Reference: "prt_test", TransactionId: "wallet-test",
            OrderId: not null, Problem: "Amount doesn't match" }, "Wallet mismatch, currency and transaction identifiers didn't load.");
        writeCount = transport.Writes.Count;
        await MustFail(() => board.SetPaymentAsync(workspace, order.Task.Id, new(InboxTaskPayment.Collected, 99), token), "Someone changed");
        Check(transport.Writes.Count == writeCount, "The phone tried to overwrite a wallet payment.");

        var day = new DateOnly(2026, 12, 17);
        var changedExpiry = await board.SetValidUntilAsync(workspace, quote.Id, day, token);
        Check(transport.Writes.Last().Path == "/api/tasks/14/valid-until" &&
            transport.Writes.Last().Body.GetProperty("validUntil").GetDateTime().ToLocalTime().TimeOfDay == new TimeSpan(23, 59, 0) &&
            changedExpiry.Task.ValidUntil == day, "Valid until must round-trip as the end of the selected day.");
        var clearedExpiry = await board.SetValidUntilAsync(workspace, quote.Id, null, token);
        Check(transport.Writes.Last().Body.GetProperty("validUntil").ValueKind == JsonValueKind.Null && clearedExpiry.Task.ValidUntil is null &&
            clearedExpiry.Task.Updates.Any(update => update.Text == "Removed the quote's expiry date."), "Clearing expiry must send an explicit null and use the returned history.");
        await Role("Analyst", "analytics.tasks");
        await MustFail(() => board.SetValidUntilAsync(workspace, quote.Id, day, token), "change tasks");
        await Role("Owner");

        transport.FailCreate = true;
        var uncertain = Guid.NewGuid();
        await MustFail(() => board.CreateAsync(workspace, uncertain, draft, token), "Couldn't confirm");
        await MustFail(() => board.CreateAsync(workspace, uncertain, draft, token), "Couldn't confirm");
        Check(transport.Writes.Count(write => write.Path == "/api/tasks") == 2, "A timed-out creation should not submit twice.");
        Console.WriteLine("Passed: linked tasks, permissions, cancellation/retry, legacy and extended statuses, wallet and delivery payments, and quote expiry.");
    }

    private static void CheckStageWords()
    {
        void Labels(string kind, params string[] labels) => Check(TaskBoardWords.MenuStates(kind, "Open")
            .Select(state => TaskBoardWords.State(kind, state)).SequenceEqual(labels), $"Wrong {kind} status menu.");
        Labels("Order", "New", "In progress", "Waiting on customer", "Delivered", "Cancelled");
        Labels("Quote", "To prepare", "Sent", "Accepted", "Declined");
        Labels("Booking", "To confirm", "Waiting on customer", "Completed", "Cancelled");
        Labels("Issue", "New", "In progress", "Waiting on customer", "Resolved", "Cancelled");
        Labels("CallBack", "To call", "Couldn't reach", "Called", "Cancelled");
        Labels("Other", "To do", "In progress", "Waiting", "Done", "Cancelled");
        Check(TaskBoardWords.MenuStates("Quote", "In progress").Contains("In progress"), "The menu lost the task's older current state.");
        Check(!TaskBoardWords.OffersState("Quote", "In progress") && !TaskBoardWords.OffersState("Booking", TaskStages.Confirmed), "A stage the product doesn't offer appeared as an option.");
        Check(TaskBoardWords.HistoryMoved("Quote", "Waiting") == "Marked it sent." && TaskBoardWords.Finish("Order") == "Mark delivered", "Status actions use the wrong words.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static async Task MustFail(Func<Task> request, string text)
    {
        try { await request(); }
        catch (InvalidOperationException error) when (error.Message.Contains(text, StringComparison.Ordinal)) { return; }
        throw new Exception($"Expected a validation error: {text}");
    }

    private sealed class TaskTransport : HttpMessageHandler
    {
        public Guid Connection { get; } = Guid.NewGuid();
        public List<(string Path, JsonElement Body)> Writes { get; } = [];
        public bool Urgent { get; set; }
        public bool FailCreate { get; set; }
        public bool FailList { get; set; }
        public bool HoldList { get; set; }
        public bool UpdatedContract { get; set; }
        public string? WalletState { get; set; }
        private string? _assignee = "owner";
        private string? _note;
        private string? _stateHistory;
        private string _state = "InProgress";
        private string _stage = TaskStages.OnItsWay;
        private string? _payment;
        private DateTime? _valid = new(2026, 12, 1, 22, 59, 0, DateTimeKind.Utc);
        private bool _validChanged;
        private DateTime _updated = new(2026, 12, 1, 15, 0, 0, DateTimeKind.Utc);
        private object Customer(string sender) => new { name = "Same name", channel = "whatsapp", connectionId = Connection, sender };
        private object TaskJson(int number = 12, string sender = "customer@example.test", string? state = null) => new
        {
            number, kind = UpdatedContract && number == 13 ? "Booking" : UpdatedContract && number == 14 ? "Quote" : "Order",
            title = "Confirm item", customer = Customer(sender), state = !UpdatedContract ? state ?? _state :
                number == 14 ? "Waiting" : _stage is TaskStages.OnItsWay or TaskStages.ReadyForPickup ? "InProgress" : _stage,
            stage = !UpdatedContract ? null : number == 13 ? TaskStages.Confirmed : number == 14 ? "Waiting" : _stage,
            payment = number == 12 ? Payment() : null, validUntil = UpdatedContract && number == 14 ? _valid : null, urgent = Urgent,
            raisedBy = "Kora", raisedByAgent = true, raisedAt = _updated, lastActivityAt = _updated,
            assignee = _assignee is null ? null : new { id = _assignee, name = "Person" },
            history = History(number),
        };
        private object? Payment() => WalletState is { } checkoutState
            ? new { state = checkoutState, amount = 42, currency = "USD", reference = "prt_test", transactionId = "wallet-test",
                orderId = Connection, problem = "Amount doesn't match" }
            : _payment is null ? null : new { state = _payment, amount = 1500, currency = "NGN",
                paidAt = _payment == InboxTaskPayment.Collected ? (DateTime?)_updated : null,
                collectedBy = _payment == InboxTaskPayment.Collected ? "Server teammate" : null };
        private IEnumerable<object> History(int number)
        {
            if (_stateHistory is not null) yield return new { at = _updated, action = "state", who = "Owner", value = _stateHistory };
            if (_note is not null) yield return new { at = _updated, action = "note", who = "Owner", note = _note };
            if (UpdatedContract && number == 13) yield return new { at = _updated, action = "booked", who = "Kora" };
            if (number == 12 && _payment is not null) yield return new { at = _updated, action = "payment", who = "Server teammate", value = _payment };
            if (number == 14 && _validChanged) yield return new { at = _updated, action = "valid", who = "Owner", value = _valid is null ? "cleared" : "2026-12-17" };
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Headers.Authorization?.Parameter == "test-token", "Missing session token.");
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get)
            {
                if (HoldList && path == "/api/tasks") await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return path switch
                {
                    "/api/tasks" => FailList ? new(HttpStatusCode.ServiceUnavailable) : Reply(new[] { TaskJson(), TaskJson(13, "somebody-else"), TaskJson(14, state: "Done") }),
                    "/api/tasks/setup" => UpdatedContract ? Reply(new { chatPayments = true }) : new(HttpStatusCode.NotFound),
                    "/api/tasks/questions" => Reply(Array.Empty<object>()),
                    "/api/tasks/team" => Reply(new { people = new[] { new { id = "owner", name = "Owner" }, new { id = "teammate", name = "Teammate" } } }),
                    "/api/conversations" => Reply(new[] { new { connectionId = Connection, sender = "customer@example.test", name = "Customer", channel = "whatsapp" } }),
                    "/api/customers/resolve" => Reply(new { profile = new { customer = new { email = "customer@test.invalid" } } }),
                    _ => throw new Exception($"Unexpected route: {path}"),
                };
            }
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(token);
            Writes.Add((path, body));
            _updated = _updated.AddSeconds(1);
            switch (path)
            {
                case "/api/tasks": return FailCreate ? new(HttpStatusCode.ServiceUnavailable) : Reply(TaskJson(15));
                case "/api/tasks/12/notes": _note = body.GetProperty("text").GetString(); break;
                case "/api/tasks/12/assignee": _assignee = body.GetProperty("assigneeId").GetString(); break;
                case "/api/tasks/12/state":
                    _stateHistory = body.GetProperty("state").GetString()!;
                    if (UpdatedContract) _stage = _stateHistory;
                    else _state = _stateHistory;
                    break;
                case "/api/tasks/12/payment": _payment = body.GetProperty("state").GetString(); break;
                case "/api/tasks/14/valid-until":
                    _validChanged = true;
                    var value = body.GetProperty("validUntil");
                    _valid = value.ValueKind == JsonValueKind.Null ? null : value.GetDateTime();
                    return Reply(TaskJson(14));
                default: throw new Exception($"Unexpected task change: {path}");
            }
            return Reply(TaskJson());
        }
        private static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK) { Content = JsonContent.Create(data) };
    }
}
