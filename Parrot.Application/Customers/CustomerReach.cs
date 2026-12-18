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

    public bool Reaches(CustomerIdentity identity) => Connections.Contains(identity.ConnectionId);

    /// <summary>
    /// A customer's last-seen time covers their own channels, not linked profiles'. It is shown only when
    /// every one of those channels is reachable, so it can't hint at activity elsewhere.
    /// </summary>
    public bool SeesLatestActivity(Customer customer) =>
        customer.Identities.Where(i => i.CustomerId == customer.Id).All(Reaches);
}
