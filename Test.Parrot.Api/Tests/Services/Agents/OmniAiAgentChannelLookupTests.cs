using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Parrot.Application.Agents;
using Parrot.Application.Conversations;
using Parrot.Domain.Exceptions;
using Parrot.Infrastructure.Agents;

namespace Test.Parrot.Api.Tests.Services.Agents;

public class OmniAiAgentChannelLookupTests
{
    private const string Workspace = "workspace-1";
    private static readonly Guid Answered = Guid.NewGuid();
    private static readonly Guid Unanswered = Guid.NewGuid();
    private static readonly ConversationAgentRef Tolu = new("agt_1", "Tolu");

    private readonly Mock<IAgentOrchestratorClient> _orchestrator = new();

    [Fact]
    public async Task IsAgentLiveAsync_AnswersForTheNumberTheMessageCameIn()
    {
        _orchestrator.Setup(o => o.GetConnectionAgentsAsync(Workspace, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, IReadOnlyList<ConversationAgentRef>> { [Answered] = [Tolu] });
        OmniAiAgentChannelLookup lookup = Lookup();

        Assert.True(await lookup.IsAgentLiveAsync(Workspace, "whatsapp", Answered, CancellationToken.None));
        // Another WhatsApp number of the same workspace, with no agent on it.
        Assert.False(await lookup.IsAgentLiveAsync(Workspace, "whatsapp", Unanswered, CancellationToken.None));
        _orchestrator.Verify(o => o.GetChannelAgentMapAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IsAgentLiveAsync_WithNoNumber_AnswersForTheChannelKind()
    {
        _orchestrator.Setup(o => o.GetChannelAgentMapAsync(Workspace, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, ConversationAgentRef> { ["whatsapp"] = Tolu });
        OmniAiAgentChannelLookup lookup = Lookup();

        Assert.True(await lookup.IsAgentLiveAsync(Workspace, "whatsapp", null, CancellationToken.None));
    }

    [Fact]
    public async Task IsAgentLiveAsync_WhenTheAiServiceCantBeReached_SendsTheMessageToTheTeam()
    {
        _orchestrator.Setup(o => o.GetConnectionAgentsAsync(Workspace, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ServiceUnavailableException("The AI service could not be reached.", new HttpRequestException()));
        OmniAiAgentChannelLookup lookup = Lookup();

        Assert.False(await lookup.IsAgentLiveAsync(Workspace, "whatsapp", Answered, CancellationToken.None));
    }

    [Fact]
    public async Task IsAgentLiveAsync_AsksTheAiServiceOncePerWorkspaceWhileFresh()
    {
        _orchestrator.Setup(o => o.GetConnectionAgentsAsync(Workspace, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, IReadOnlyList<ConversationAgentRef>> { [Answered] = [Tolu] });
        OmniAiAgentChannelLookup lookup = Lookup();

        await lookup.IsAgentLiveAsync(Workspace, "whatsapp", Answered, CancellationToken.None);
        await lookup.IsAgentLiveAsync(Workspace, "whatsapp", Unanswered, CancellationToken.None);

        _orchestrator.Verify(o => o.GetConnectionAgentsAsync(Workspace, It.IsAny<CancellationToken>()), Times.Once);
    }

    private OmniAiAgentChannelLookup Lookup() => new(
        _orchestrator.Object,
        new MemoryCache(new MemoryCacheOptions()),
        NullLogger<OmniAiAgentChannelLookup>.Instance);
}
