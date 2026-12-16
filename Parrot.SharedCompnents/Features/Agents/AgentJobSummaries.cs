namespace Parrot.Web.Components.Pages.Dashboard.AiAgents;

/// <summary>
/// Keeps each agent's job summary true to its job. The AI service rewrites the summary a few seconds after the job
/// changes (its brief, job, role or description), and says nothing when it has. Until then the old summary describes
/// a job the agent no longer has, so it is set aside and the owner's own words show instead, through any read that
/// still brings it back, until a read brings a new one.
/// </summary>
public sealed class AgentJobSummaries
{
    private readonly Dictionary<string, string> _outdated = new(StringComparer.Ordinal);

    /// <summary>What the AI service writes the summary from.</summary>
    public static string JobOf(AiAgent agent) =>
        string.Join('\n', agent.Settings.Brief?.Summary ?? string.Empty, agent.Settings.UseCase ?? string.Empty, agent.Settings.CustomRole, agent.Description);

    /// <summary>Notes the job each agent was read with, and hides a summary set aside that hasn't been rewritten yet.</summary>
    public void Track(IEnumerable<AiAgent> agents)
    {
        foreach (AiAgent agent in agents)
        {
            agent.JobSummaryReadWith = JobOf(agent);
            if (!_outdated.TryGetValue(agent.Id, out string? outdated)) continue;
            // Rewritten to the very same words, it stays hidden for the session: the owner's words show, which is no loss.
            if (agent.JobSummary == outdated) agent.JobSummary = string.Empty;
            else _outdated.Remove(agent.Id);
        }
    }

    /// <summary>After a save: sets the summary aside when the job it was written from has changed.</summary>
    public void SetAsideIfJobChanged(AiAgent agent)
    {
        if (agent.JobSummary.Length == 0 || JobOf(agent) == agent.JobSummaryReadWith) return;
        _outdated[agent.Id] = agent.JobSummary;
        agent.JobSummary = string.Empty;
    }
}
