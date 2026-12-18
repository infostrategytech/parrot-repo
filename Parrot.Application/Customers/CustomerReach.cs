using Parrot.Application.Teams;
using Parrot.Domain.Entities;

namespace Parrot.Application.Customers;

/// <summary>
/// The customers a channel-limited team member may see: those who wrote on one of their connections,
/// and those added by hand for one of their channels who haven't written yet.
/// </summary>
public sealed record CustomerReach(IReadOnlySet<Guid> Connections, IReadOnlySet<string> Channels)
{
    /// <summary>Null when the person reaches every channel.</summary>
    public static CustomerReach? For(WorkspaceAccess access) =>
        access.AllowedConnections is { } connections ? new CustomerReach(connections, access.Channels) : null;

    public bool Reaches(Customer customer) =>
        customer.Identities.Count == 0
            ? customer.ChannelPlatform is { } platform && Channels.Contains(platform.Trim().ToLowerInvariant())
            : customer.Identities.Any(i => Connections.Contains(i.ConnectionId));
}
