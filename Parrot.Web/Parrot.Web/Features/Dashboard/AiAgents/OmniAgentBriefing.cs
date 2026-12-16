using Parrot.Web.Features.Dashboard.Knowledge;

namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>
/// The job description written without the AI (<see cref="BasicAgentBriefing"/>), with "Test as a customer" offered
/// once the AI service answers it ("OmniAi:AgentTest"). The test chat itself talks to <see cref="OmniAgentTests"/>.
/// </summary>
public sealed class OmniAgentBriefing(IConfiguration configuration) : BasicAgentBriefing
{
    public override bool CanTry => OmniKnowledgeMemory.IsOn(configuration, "OmniAi:AgentTest");
}
