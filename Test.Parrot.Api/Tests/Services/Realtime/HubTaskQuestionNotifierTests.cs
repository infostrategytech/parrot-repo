using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Parrot.Api.Realtime;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Tasks;
using Parrot.Application.Teams;
using Parrot.Domain.Enums;
using Test.Parrot.Api.Tests.Services.Teams;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Services.Realtime;

// A changed question is pushed only to the person who asked, the person asked and the owner, while they can still
// work the task, and a failing push never fails the change.
public sealed class HubTaskQuestionNotifierTests
{
    private const string Owner = "owner";
    private const string Ws = "ws-1";

    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeTeamRepository _team = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeOnlineSessionStore _sessions = new();
    private readonly RealtimeAudience _audience;
    private readonly Mock<IClientProxy> _proxy = new();
    private readonly Mock<IHubClients> _clients = new();
    private readonly Guid _whatsApp;
    private IReadOnlyList<string>? _addressed;

    public HubTaskQuestionNotifierTests()
    {
        _workspaces.Seed(Ws, Owner);
        _whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);
        _connections.Add(Ws, MessagingPlatform.Instagram);
        ServiceCollection services = new();
        services.AddScoped<IWorkspaceAccessService>(_ => TeamFixture.Access(_workspaces, _team, _connections));
        _audience = new RealtimeAudience(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), NullLogger<RealtimeAudience>.Instance);
        _clients.Setup(c => c.Clients(It.IsAny<IReadOnlyList<string>>()))
            .Callback<IReadOnlyList<string>>(ids => _addressed = ids)
            .Returns(_proxy.Object);
    }

    private HubTaskQuestionNotifier Notifier()
    {
        Mock<IHubContext<MessagingHub>> hub = new();
        hub.SetupGet(h => h.Clients).Returns(_clients.Object);
        return new HubTaskQuestionNotifier(_sessions, hub.Object, _audience, NullLogger<HubTaskQuestionNotifier>.Instance);
    }

    private async Task Online(string userId, string connection)
    {
        _audience.Register(connection, userId, Ws);
        await _sessions.RegisterAsync(Ws, connection);
    }

    private static TaskQuestionChangedEvent Change(string askedBy = "ada", string askedOf = "eve") =>
        new(Guid.NewGuid(), 1, TaskQuestionService.Asked, new TaskPersonResponse(askedBy, askedBy), new TaskPersonResponse(askedBy, askedBy), new TaskPersonResponse(askedOf, askedOf));

    [Fact]
    public async Task APush_ReachesTheTwoPeopleAndTheOwner_NotTheRestOfTheTeam()
    {
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "eve", Ws, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "fay", Ws, WorkspaceRoles.ConversationManager);
        await Online(Owner, "c-owner");
        await Online("ada", "c-ada");
        await Online("eve", "c-eve");
        await Online("fay", "c-fay");
        TaskQuestionChangedEvent change = Change();

        await Notifier().ChangedAsync(Ws, _whatsApp, change, default);

        Assert.Equal(["c-ada", "c-eve", "c-owner"], _addressed!.Order(StringComparer.Ordinal));
        _proxy.Verify(p => p.SendCoreAsync(MessagingHub.TaskQuestionChangedMethod,
            It.Is<object?[]>(args => args.Length == 1 && args[0] == change), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task APersonWhoseChannelsNoLongerReachTheConversation_IsNotTold()
    {
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        _team.Grant(Owner, "eve", Ws, WorkspaceRoles.ConversationManager, [WorkspaceChannels.Instagram]);
        await Online("ada", "c-ada");
        await Online("eve", "c-eve");

        await Notifier().ChangedAsync(Ws, _whatsApp, Change(), default);

        Assert.Equal(["c-ada"], _addressed);
    }

    [Fact]
    public async Task NobodyToTell_SendsNothing()
    {
        _team.Grant(Owner, "fay", Ws, WorkspaceRoles.ConversationManager);
        await Online("fay", "c-fay");

        await Notifier().ChangedAsync(Ws, _whatsApp, Change(), default);

        _proxy.Verify(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AFailingPush_DoesntFailTheChange()
    {
        _team.Grant(Owner, "ada", Ws, WorkspaceRoles.ConversationManager);
        await Online("ada", "c-ada");
        _proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("hub down"));

        await Notifier().ChangedAsync(Ws, _whatsApp, Change(), default);
    }
}
