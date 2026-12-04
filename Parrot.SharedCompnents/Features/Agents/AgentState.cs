using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Parrot.Web.Features.Dashboard.AiAgents;

/// <summary>Where an agent stands: answering customers, turned off, or saved but never turned on.</summary>
public enum AgentState { Live, Off, Draft }

/// <summary>
/// What every screen says about an agent, in one place so the web and the phone agree (designer, 30 November 2026:
/// the phone's Agents mirrors the web's).
/// </summary>
public static class AgentStates
{
    public static AgentState Of(AiAgent agent) => agent.IsDraft ? AgentState.Draft : agent.IsActive ? AgentState.Live : AgentState.Off;

    /// <summary>
    /// It has been told its job: a job description, or (agents created before there was one) a description of its own.
    /// The web's agent page decides the same way.
    /// </summary>
    public static bool Told(AiAgent agent) =>
        agent.Settings.Brief is { IsEmpty: false } || (agent.Settings.Brief is null && !string.IsNullOrWhiteSpace(agent.Description));

    /// <summary>Its job as owners read it: "Customer support", or the owner's own words for one of their own.</summary>
    public static string JobName(AiAgent agent) => AgentRole.NameOf(agent.Settings);

    /// <summary>
    /// Why it can't be turned on yet, in the owner's words, or null when it can: it needs its job first, then somewhere
    /// to answer (the web's Turn on asks the same).
    /// </summary>
    public static string? WhyNotOn(AiAgent agent) =>
        !Told(agent) ? $"Tell {agent.Name} its job first."
        : agent.ChannelCount == 0 ? $"Choose where {agent.Name} answers first."
        : null;

    /// <summary>The channels it answers on, as keys ("whatsapp"), in the order they're kept.</summary>
    public static IReadOnlyList<string> Channels(AiAgent agent) =>
        agent.Channels.Where(channel => channel.IsEnabled).Select(channel => channel.Key.ToLowerInvariant()).ToList();
}

/// <summary>
/// Where agents can't be reached yet (the phone in real mode, until it's connected to the agents API): screens say
/// so plainly rather than showing an empty list as if there were no agents.
/// </summary>
public sealed class UnavailableAgentStore : IAgentStore
{
    public bool Available => false;

    public Task<IReadOnlyList<AiAgent>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AiAgent>>([]);

    public Task<AiAgent> CreateAsync(AiAgent agent, CancellationToken cancellationToken = default) => throw Unavailable();
    public Task SaveAsync(AiAgent agent, CancellationToken cancellationToken = default) => throw Unavailable();
    public Task SetLiveAsync(string agentId, bool on, CancellationToken cancellationToken = default) => throw Unavailable();
    public Task DeleteAsync(string agentId, CancellationToken cancellationToken = default) => throw Unavailable();

    private static InvalidOperationException Unavailable() => new("Agents aren't connected here yet.");
}
