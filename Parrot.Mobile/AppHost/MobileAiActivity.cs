using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

public sealed record MobileAiActivitySnapshot(
    AgentToday? Today = null,
    IReadOnlyList<int>? Week = null,
    DateOnly? WeekEndingOn = null,
    bool OwnerOnly = false);

public interface IMobileAiActivity
{
    bool Available { get; }
    Task<MobileAiActivitySnapshot> ReadAsync(CancellationToken cancellationToken);
    Task<MobileAiActivitySnapshot> ReadTodayAsync(CancellationToken cancellationToken) => ReadAsync(cancellationToken);
    Task<MobileAiActivitySnapshot> ReadAgentAsync(string agentId, string? channel, CancellationToken cancellationToken) =>
        ReadAsync(cancellationToken);
}

internal sealed class UnavailableMobileAiActivity : IMobileAiActivity
{
    public bool Available => false;
    public Task<MobileAiActivitySnapshot> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new MobileAiActivitySnapshot());
}
