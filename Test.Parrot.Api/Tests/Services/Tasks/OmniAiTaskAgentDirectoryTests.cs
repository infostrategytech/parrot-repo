using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Parrot.Application.Agents;
using Parrot.Application.Conversations;
using Parrot.Infrastructure.Agents;

namespace Test.Parrot.Api.Tests.Services.Tasks;

// Naming a task's agent from the AI service: by id among all its agents, or the one agent on the connection;
// cached a minute; never an error.
public sealed class OmniAiTaskAgentDirectoryTests
{
    private const string Ws = "ws-1";
    private static readonly Guid Shop = Guid.NewGuid();

    private readonly Mock<IAgentOrchestratorClient> _orchestrator = new();
    private readonly OmniAiTaskAgentDirectory _directory;

    public OmniAiTaskAgentDirectoryTests()
    {
        _directory = new OmniAiTaskAgentDirectory(_orchestrator.Object, new MemoryCache(new MemoryCacheOptions()), NullLogger<OmniAiTaskAgentDirectory>.Instance);
        _orchestrator.Setup(o => o.ListAgentsAsync(Ws, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new ConversationAgentRef("agt_kora", "Kora"), new ConversationAgentRef("agt_off", "Switched off")]);
    }

    [Fact]
    public async Task By_id_it_finds_any_agent_of_the_workspace_live_or_not()
    {
        Assert.Equal("Kora", (await _directory.FindAsync(Ws, "agt_kora", Shop, default))?.Name);
        Assert.Equal("Switched off", (await _directory.FindAsync(Ws, "agt_off", Shop, default))?.Name);
        Assert.Null(await _directory.FindAsync(Ws, "agt_unknown", Shop, default));
    }

    [Fact]
    public async Task Without_an_id_only_a_connection_with_exactly_one_agent_names_one()
    {
        Guid shared = Guid.NewGuid();
        _orchestrator.Setup(o => o.GetConnectionAgentsAsync(Ws, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, IReadOnlyList<ConversationAgentRef>>
            {
                [Shop] = [new ConversationAgentRef("agt_ada", "Ada")],
                [shared] = [new ConversationAgentRef("agt_a", "A"), new ConversationAgentRef("agt_b", "B")],
            });

        Assert.Equal("agt_ada", (await _directory.FindAsync(Ws, null, Shop, default))?.Id);
        Assert.Null(await _directory.FindAsync(Ws, null, shared, default));
        Assert.Null(await _directory.FindAsync(Ws, null, Guid.NewGuid(), default));
    }

    [Fact]
    public async Task The_agent_list_is_asked_for_once_a_minute_per_workspace()
    {
        await _directory.FindAsync(Ws, "agt_kora", Shop, default);
        await _directory.FindAsync(Ws, "agt_off", Shop, default);

        _orchestrator.Verify(o => o.ListAgentsAsync(Ws, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task When_the_ai_service_fails_the_agent_is_unknown_not_an_error()
    {
        _orchestrator.Setup(o => o.ListAgentsAsync(Ws, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("down"));
        _orchestrator.Setup(o => o.GetConnectionAgentsAsync(Ws, It.IsAny<CancellationToken>())).ThrowsAsync(new HttpRequestException("down"));

        Assert.Null(await _directory.FindAsync(Ws, "agt_kora", Shop, default));
        Assert.Null(await _directory.FindAsync(Ws, null, Shop, default));
    }
}
