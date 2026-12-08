using Parrot.Web.Features.Dashboard.Channels.Models;

namespace Parrot.SharedComponents.Features.Channels;

/// <summary>
/// The phone's channels: where each stands, and connecting one through its provider's own window (designer,
/// 24 November 2026: the Tech Provider path only, Meta's Embedded Signup for WhatsApp; no manual setup and no move from
/// another provider on the phone). Listing, setup and disconnect are separate capabilities.
/// </summary>
public interface IChannelConnections
{
    /// <summary>Whether channels can be listed.</summary>
    bool Available { get; }

    /// <summary>Whether this app supports the embedded setup and test flow.</summary>
    bool CanSetUp => Available;

    /// <summary>Whether this particular account can be disconnected by the signed-in member.</summary>
    bool CanDisconnect(BusinessChannel channel) => CanSetUp && channel.Status == ChannelStatus.Connected;

    /// <summary>Channels visible to this workspace, in the web's order.</summary>
    Task<IReadOnlyList<BusinessChannel>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The provider's window has handed back: link the account the business picked there. Returns the channel with its
    /// account (the number, handle or Page) and ready for the test message. Throws <see cref="ChannelConnectException"/>
    /// with words the business can act on when the account can't be linked.
    /// </summary>
    Task<BusinessChannel> ConnectAsync(ChannelId channel, ChannelPath path, CancellationToken cancellationToken = default);

    /// <summary>The test message: true once one has arrived, and the channel is then connected. False: not yet.</summary>
    Task<bool> CheckTestMessageAsync(ChannelId channel, CancellationToken cancellationToken = default);

    /// <summary>New messages stop arriving there, and agents stop replying there.</summary>
    Task DisconnectAsync(BusinessChannel channel, CancellationToken cancellationToken = default);

    /// <summary>A setup left part-way (waiting for its test message) is forgotten, so it can start again.</summary>
    Task ForgetSetupAsync(ChannelId channel, CancellationToken cancellationToken = default);
}

/// <summary>Linking the account failed, with the reason in the business's terms.</summary>
public sealed class ChannelConnectException(string message) : Exception(message);

/// <summary>The placeholder used when no connections provider is configured.</summary>
public sealed class UnavailableChannelConnections : IChannelConnections
{
    public bool Available => false;
    public Task<IReadOnlyList<BusinessChannel>> ListAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BusinessChannel>>([]);
    public Task<BusinessChannel> ConnectAsync(ChannelId channel, ChannelPath path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<bool> CheckTestMessageAsync(ChannelId channel, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task DisconnectAsync(BusinessChannel channel, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task ForgetSetupAsync(ChannelId channel, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
