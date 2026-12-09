using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

public enum MobileAgentDirectoryStatus { Loaded, SignInRequired, Forbidden, Unavailable }

public sealed record MobileAgentDirectoryResult(MobileAgentDirectoryStatus Status,
    IReadOnlyList<AiAgent> Agents, bool ChannelsLoaded = false);

/// <summary>Read-only: the live list cannot call any of the editable demo store actions.</summary>
public interface IMobileAgentDirectory
{
    bool Available { get; }
    Task<MobileAgentDirectoryResult> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>Capabilities and scope for the live store; the demo uses the normal local store.</summary>
public interface IMobileAgentManagement : IAgentStore
{
    object? WorkspaceSession { get; }
    bool CanCreate { get; }
    bool CanEdit { get; }
    bool ChannelsLoaded { get; }
    bool CanDelete(AiAgent agent);
}

public sealed class MobileAgentSaveException(string message, System.Net.HttpStatusCode? status = null)
    : HttpRequestException(message, null, status);

internal sealed class MobileOmniAgentCapabilities(IAgentStore store) : IAgentCapabilities
{
    public bool CanReply => store is IMobileAgentManagement { CanEdit: true };
}

internal sealed class UnavailableMobileAgentDirectory : IMobileAgentDirectory
{
    public bool Available => false;
    public Task<MobileAgentDirectoryResult> ReadAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new MobileAgentDirectoryResult(MobileAgentDirectoryStatus.Unavailable, []));
}
