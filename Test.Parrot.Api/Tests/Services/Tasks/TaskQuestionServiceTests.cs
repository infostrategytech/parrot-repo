using Microsoft.AspNetCore.Identity;
using Moq;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Tasks;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Services.Tasks;

// Questions about a task between teammates, over in-memory fakes: who can ask whom, that the task stays as it was,
// that only the two of them and the owner read the words, and that anything outside the caller's reach is not found
// exactly as something that doesn't exist.
public sealed class TaskQuestionServiceTests
{
    private const string Owner = "owner";
    private const string Ws = "ws-1";
    private const string Elsewhere = "ws-2";

    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeWorkTaskRepository _tasks = new();
    private readonly FakeTaskQuestionRepository _questions;
    private readonly RecordingNotifier _notifier = new();
    private readonly Mock<UserManager<ApplicationUser>> _users =
        new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
    private readonly Dictionary<string, ApplicationUser> _people = [];
    private readonly WorkspaceAccessService _access;
    private readonly TaskService _taskService;
    private readonly TaskQuestionService _service;
    private readonly Guid _whatsApp;

    public TaskQuestionServiceTests()
    {
        _workspaces.Seed(Ws, Owner);
        _workspaces.Seed(Elsewhere, "other-owner");
        _whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);
        _connections.Add(Ws, MessagingPlatform.Instagram);

        User(Owner, "Ngozi");
        User("ada", "Ada");
        User("ben", "Ben");
        User("cy", "Cy");
        User("eve", "Eve");
        User("other-owner", "Tolu");
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "ben", Ws, WorkspaceRoles.ConversationManager, ["instagram"]);
        _team.Grant(Owner, "cy", Ws, WorkspaceRoles.Analyst);
        _team.Grant(Owner, "eve", Ws, WorkspaceRoles.ConversationManager);
        _users.Setup(u => u.FindByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => _people.GetValueOrDefault(id));

        _questions = new FakeTaskQuestionRepository(_tasks);
        _access = TeamFixture.Access(_workspaces, _team, _connections);
        _taskService = new TaskService(_tasks, _questions, _workspaces, _team, _access, _connections, _users.Object, TimeProvider.System);
        _service = new TaskQuestionService(_questions, _taskService, _notifier, TimeProvider.System, Mock.Of<IAppLogger<TaskQuestionService>>());
    }

    private void User(string id, string first) =>
        _people[id] = new ApplicationUser { Id = id, FirstName = first, Email = $"{id}@example.com" };

    private async Task<WorkspaceAccess> AccessOf(string userId, string workspaceId = Ws) =>
        await _access.GetAsync(userId, workspaceId) ?? throw new InvalidOperationException($"{userId} has no access to {workspaceId}.");

    private async Task<TaskResponse> WhatsAppTask(string workspaceId = Ws, string assignee = Owner)
    {
        Guid connection = workspaceId == Ws ? _whatsApp : _connections.Add(workspaceId, MessagingPlatform.WhatsApp);
        string by = workspaceId == Ws ? Owner : "other-owner";
        return await _taskService.CreateAsync(workspaceId, by, null,
            new SaveTaskRequest("Order", "Deliver Kemi's cake", Customer: new TaskCustomerDto("Kemi", null, null, connection, "234801"), AssigneeId: assignee), default);
    }

    private async Task<TaskQuestionResponse> Ask(string from, string to, int number, string text = "Is the red velvet still available?", Guid? requestId = null) =>
        await _service.AskAsync(Ws, from, await AccessOf(from), number, new AskTaskQuestionRequest(requestId ?? Guid.NewGuid(), to, text), default);

    private async Task<TaskQuestionResponse> Answer(string by, TaskQuestionResponse question, string text = "Yes, two left.", Guid? requestId = null, int? revision = null) =>
        await _service.AnswerAsync(Ws, by, await AccessOf(by), question.TaskNumber, question.Id,
            new AnswerTaskQuestionRequest(requestId ?? Guid.NewGuid(), revision ?? question.Revision, text), default);

    private async Task<TaskQuestionResponse> Close(string by, TaskQuestionResponse question, Guid? requestId = null) =>
        await _service.CloseAsync(Ws, by, await AccessOf(by), question.TaskNumber, question.Id,
            new CloseTaskQuestionRequest(requestId ?? Guid.NewGuid(), question.Revision), default);

    [Fact]
    public async Task Ask_LeavesTheTaskAsItWas_AndItsHistorySaysWhoWasAskedButNeverTheQuestion()
    {
        TaskResponse task = await WhatsAppTask();

        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number, "Secret recipe question");

        Assert.Equal((Owner, "ada", 1, false, (string?)null), (asked.AskedBy.Id, asked.AskedOf.Id, asked.Revision, asked.Closed, asked.Answer));
        Assert.Equal((_whatsApp, "234801"), (asked.ConnectionId, asked.Sender));
        WorkTask saved = _tasks.Rows.Single();
        Assert.Equal((Owner, WorkTaskState.Open), (saved.AssigneeId, saved.State));
        WorkTaskEvent entry = saved.History.Last();
        Assert.Equal((WorkTaskActions.Asked, "Ngozi", "Ada", "ada", (string?)null), (entry.Action, entry.Who, entry.Value, entry.TargetId, entry.Note));
        Assert.DoesNotContain(saved.History, e => (e.Value + e.Note).Contains("Secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ask_SentTwiceWithTheSameRequestId_AsksOnce()
    {
        TaskResponse task = await WhatsAppTask();
        Guid request = Guid.NewGuid();

        TaskQuestionResponse first = await Ask(Owner, "ada", task.Number, requestId: request);
        TaskQuestionResponse again = await Ask(Owner, "ada", task.Number, requestId: request);

        Assert.Equal(first.Id, again.Id);
        Assert.Single(_questions.Rows);
    }

    [Theory]
    [InlineData("ben")] // Instagram only: can't open the WhatsApp conversation.
    [InlineData("cy")] // The Analyst reads task reports but doesn't work tasks.
    [InlineData("other-owner")] // Another workspace's owner.
    [InlineData("nobody")]
    public async Task Ask_SomeoneWhoCantWorkThisTask_IsRefusedTheSameWay(string person)
    {
        TaskResponse task = await WhatsAppTask();

        ValidationException refused = await Assert.ThrowsAsync<ValidationException>(() => Ask(Owner, person, task.Number));

        Assert.Equal("That person can't be asked about this task.", refused.Message);
        Assert.Empty(_questions.Rows);
    }

    [Fact]
    public async Task Ask_Yourself_IsRefused()
    {
        TaskResponse task = await WhatsAppTask();

        await Assert.ThrowsAsync<ValidationException>(() => Ask("ada", "ada", task.Number));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Ask_WithNothingWritten_IsRefused(string text)
    {
        TaskResponse task = await WhatsAppTask();

        ValidationException refused = await Assert.ThrowsAsync<ValidationException>(() => Ask(Owner, "ada", task.Number, text));

        Assert.Equal("Write your question.", refused.Message);
    }

    [Fact]
    public async Task Ask_LongerThanTheLimit_IsRefused()
    {
        TaskResponse task = await WhatsAppTask();

        await Assert.ThrowsAsync<ValidationException>(() => Ask(Owner, "ada", task.Number, new string('a', TaskQuestionService.MaxText + 1)));
    }

    [Fact]
    public async Task Ask_TheSamePersonAgainWhileTheFirstIsOpen_IsAConflict_AndAfterClosingItIsFine()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse first = await Ask(Owner, "ada", task.Number);

        await Assert.ThrowsAsync<ConflictException>(() => Ask(Owner, "ada", task.Number));
        TaskQuestionResponse toEve = await Ask(Owner, "eve", task.Number);
        await Close(Owner, first);
        TaskQuestionResponse again = await Ask(Owner, "ada", task.Number);

        Assert.NotEqual(first.Id, again.Id);
        Assert.Equal("eve", toEve.AskedOf.Id);
    }

    [Fact]
    public async Task Ask_OnAClosedTask_IsRefused()
    {
        TaskResponse task = await WhatsAppTask();
        await _taskService.SetStateAsync(Ws, Owner, null, task.Number, "Done", default);

        await Assert.ThrowsAsync<ValidationException>(() => Ask(Owner, "ada", task.Number));
    }

    [Fact]
    public async Task Ask_AboutATaskOutsideYourChannels_IsNotFound_AsATaskThatDoesntExist()
    {
        TaskResponse task = await WhatsAppTask();

        NotFoundException outOfReach = await Assert.ThrowsAsync<NotFoundException>(() => Ask("ben", "ada", task.Number));
        NotFoundException missing = await Assert.ThrowsAsync<NotFoundException>(() => Ask("ben", "ada", 999));

        Assert.Equal(missing.Message, outOfReach.Message);
    }

    [Fact]
    public async Task Ask_AboutATaskWithNoConversation_IsOpenToEveryoneWhoWorksTasks()
    {
        TaskResponse walkIn = await _taskService.CreateAsync(Ws, Owner, null, new SaveTaskRequest("CallBack", "Call the walk-in back"), default);

        TaskQuestionResponse asked = await Ask("ben", "ada", walkIn.Number);

        Assert.Null(asked.ConnectionId);
    }

    [Fact]
    public async Task Teammates_AreEveryoneWhoWorksTasksAndReachesTheConversation_YouIncluded_WithTheirRoleAndWhetherTheyReply()
    {
        OwnerRole viewer = _team.Role(Owner, "Viewer", WorkspacePermissions.ConversationsView);
        User("dan", "Dan");
        _team.Grant("dan", Ws, viewer);
        TaskResponse task = await WhatsAppTask();

        List<TaskTeammateResponse> teammates = await _service.TeammatesAsync(Ws, await AccessOf("ada"), task.Number, default);

        Assert.Equal(
            [
                new TaskTeammateResponse(Owner, "Ngozi", WorkspaceRoles.Owner, true),
                new TaskTeammateResponse("ada", "Ada", WorkspaceRoles.ConversationManager, true),
                new TaskTeammateResponse("eve", "Eve", WorkspaceRoles.ConversationManager, true),
                new TaskTeammateResponse("dan", "Dan", "Viewer", false),
            ],
            teammates);
    }

    [Fact]
    public async Task Teammates_ForATaskOutsideYourChannels_IsNotFound()
    {
        TaskResponse task = await WhatsAppTask();

        await Assert.ThrowsAsync<NotFoundException>(async () => await _service.TeammatesAsync(Ws, await AccessOf("ben"), task.Number, default));
    }

    [Fact]
    public async Task Answer_ByThePersonAsked_GoesBackToTheAsker_AndTheHistoryNeverHoldsTheAnswer()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);

        TaskQuestionResponse answered = await Answer("ada", asked, "Only on Tuesdays");

        Assert.Equal(("Only on Tuesdays", 2, false), (answered.Answer, answered.Revision, answered.Closed));
        Assert.NotNull(answered.AnsweredAt);
        WorkTaskEvent entry = _tasks.Rows.Single().History.Last();
        Assert.Equal((WorkTaskActions.Answered, "Ada", "Ngozi", Owner, (string?)null), (entry.Action, entry.Who, entry.Value, entry.TargetId, entry.Note));
        TaskQuestionResponse seenByAsker = Assert.Single(await _service.ListAsync(Ws, Owner, await AccessOf(Owner), default));
        Assert.Equal("Only on Tuesdays", seenByAsker.Answer);
    }

    [Fact]
    public async Task Answer_SentTwiceWithTheSameRequestId_AnswersOnce()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);
        Guid request = Guid.NewGuid();

        TaskQuestionResponse first = await Answer("ada", asked, requestId: request);
        TaskQuestionResponse again = await Answer("ada", asked, requestId: request);

        Assert.Equal(first.Revision, again.Revision);
        Assert.Single(_tasks.Rows.Single().History, e => e.Action == WorkTaskActions.Answered);
    }

    [Fact]
    public async Task Answer_FromAScreenThatReadAnOlderRevision_IsAConflict()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask("ada", "eve", task.Number);
        await Close("ada", asked);

        ConflictException conflict = await Assert.ThrowsAsync<ConflictException>(() => Answer("eve", asked, revision: 1));

        Assert.Equal("This question changed. Refresh and try again.", conflict.Message);
    }

    [Fact]
    public async Task Answer_ASecondTime_IsAConflict()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse answered = await Answer("ada", await Ask(Owner, "ada", task.Number));

        await Assert.ThrowsAsync<ConflictException>(() => Answer("ada", answered));
    }

    [Fact]
    public async Task Answer_BySomeoneOutsideTheQuestion_IsNotFound_AsAQuestionThatDoesntExist()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);

        NotFoundException notTheirs = await Assert.ThrowsAsync<NotFoundException>(() => Answer("eve", asked));
        NotFoundException missing = await Assert.ThrowsAsync<NotFoundException>(() => Answer("eve", asked with { Id = Guid.NewGuid() }));

        Assert.Equal(missing.Message, notTheirs.Message);
        Assert.Null(_questions.Rows.Single().Answer);
    }

    [Fact]
    public async Task Answer_ByTheOwnerWhoWasntAsked_IsForbidden_ThoughTheOwnerCanReadIt()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask("ada", "eve", task.Number);

        await Assert.ThrowsAsync<ForbiddenException>(() => Answer(Owner, asked));
        Assert.Single(await _service.ForTaskAsync(Ws, Owner, await AccessOf(Owner), task.Number, default));
    }

    [Fact]
    public async Task Answer_AQuestionFromAnotherWorkspace_IsNotFound_AsAQuestionThatDoesntExist()
    {
        TaskResponse theirTask = await WhatsAppTask(Elsewhere, "other-owner");
        WorkTaskQuestion theirs = new()
        {
            WorkspaceId = Elsewhere,
            TaskId = _tasks.Rows.Single(t => t.WorkspaceId == Elsewhere).Id,
            Text = "Their question",
            AskedById = "other-owner",
            AskedByName = "Tolu",
            AskedOfId = "ada",
            AskedOfName = "Ada",
        };
        _questions.Rows.Add(theirs);
        await WhatsAppTask(); // Ws has a task with the same number.
        TaskQuestionResponse probe = new(theirs.Id, theirTask.Number, null, null, "", new("", ""), new("", ""), 1, default, default, null, null, false, null);

        NotFoundException foreign = await Assert.ThrowsAsync<NotFoundException>(() => Answer("ada", probe));
        NotFoundException missing = await Assert.ThrowsAsync<NotFoundException>(() => Answer("ada", probe with { Id = Guid.NewGuid() }));

        Assert.Equal(missing.Message, foreign.Message);
        Assert.Null(theirs.Answer);
    }

    [Fact]
    public async Task Close_ByTheAsker_ClosesIt_AndClosingAgainChangesNothing()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse answered = await Answer("ada", await Ask(Owner, "ada", task.Number));

        TaskQuestionResponse closed = await Close(Owner, answered);
        TaskQuestionResponse again = await Close(Owner, answered);

        Assert.True(closed.Closed);
        Assert.Equal(closed.Revision, again.Revision);
        Assert.Empty(await _service.ListAsync(Ws, Owner, await AccessOf(Owner), default));
    }

    [Fact]
    public async Task Close_ByThePersonAsked_IsForbidden()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);

        await Assert.ThrowsAsync<ForbiddenException>(() => Close("ada", asked));
        Assert.False(_questions.Rows.Single().IsClosed);
    }

    [Fact]
    public async Task List_IsTheQuestionsYouAskedOrWereAsked_AndTheOwnerSeesEveryOpenOne()
    {
        TaskResponse task = await WhatsAppTask();
        await Ask("ada", "eve", task.Number);

        Assert.Single(await _service.ListAsync(Ws, "ada", await AccessOf("ada"), default));
        Assert.Single(await _service.ListAsync(Ws, "eve", await AccessOf("eve"), default));
        Assert.Single(await _service.ListAsync(Ws, Owner, await AccessOf(Owner), default));
        Assert.Empty(await _service.ListAsync(Ws, "ben", await AccessOf("ben"), default));
    }

    [Fact]
    public async Task ForTask_ATeammateNotPartOfTheQuestion_SeesNoneOfIt()
    {
        TaskResponse task = await WhatsAppTask();
        await Ask("ada", "eve", task.Number);
        User("fay", "Fay");
        _team.Grant(Owner, "fay", Ws, WorkspaceRoles.ConversationManager);

        Assert.Empty(await _service.ForTaskAsync(Ws, "fay", await AccessOf("fay"), task.Number, default));
    }

    [Fact]
    public async Task ClosingTheTask_ClosesItsOpenQuestions()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);

        await _taskService.SetStateAsync(Ws, Owner, null, task.Number, "Cancelled", default);

        TaskQuestionResponse closed = Assert.Single(await _service.ForTaskAsync(Ws, Owner, await AccessOf(Owner), task.Number, default));
        Assert.True(closed.Closed);
        Assert.Equal(asked.Revision + 1, closed.Revision);
        await Assert.ThrowsAsync<ConflictException>(() => Answer("ada", closed));
    }

    [Fact]
    public async Task EachChange_IsPushedToThePeopleItsFor_WithWhoMadeIt_AndNeverTheWords()
    {
        TaskResponse task = await WhatsAppTask();

        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number, "Secret recipe question");
        TaskQuestionResponse answered = await Answer("ada", asked, "Secret recipe answer");
        await Close(Owner, answered);

        Assert.Equal([TaskQuestionService.Asked, TaskQuestionService.Answered, TaskQuestionService.Closed], _notifier.Pushed.Select(p => p.Change.Change));
        Assert.Equal([Owner, "ada", Owner], _notifier.Pushed.Select(p => p.Change.By.Id));
        Assert.All(_notifier.Pushed, p =>
        {
            Assert.Equal((Ws, (Guid?)_whatsApp, asked.Id, task.Number), (p.WorkspaceId, p.ConnectionId, p.Change.QuestionId, p.Change.TaskNumber));
            Assert.Equal(("Ngozi", "Ada"), (p.Change.AskedBy.Name, p.Change.AskedOf.Name));
        });
        Assert.DoesNotContain(_notifier.Pushed, p => p.Change.ToString().Contains("Secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARefusedChange_IsNotPushed()
    {
        TaskResponse task = await WhatsAppTask();
        TaskQuestionResponse asked = await Ask(Owner, "ada", task.Number);

        await Assert.ThrowsAsync<ForbiddenException>(() => Close("ada", asked));
        await Assert.ThrowsAsync<ValidationException>(() => Ask(Owner, "ben", task.Number));

        Assert.Single(_notifier.Pushed);
    }

    private sealed class RecordingNotifier : ITaskQuestionNotifier
    {
        public List<(string WorkspaceId, Guid? ConnectionId, TaskQuestionChangedEvent Change)> Pushed { get; } = [];

        public Task ChangedAsync(string workspaceId, Guid? connectionId, TaskQuestionChangedEvent change, CancellationToken ct)
        {
            Pushed.Add((workspaceId, connectionId, change));
            return Task.CompletedTask;
        }
    }
}
