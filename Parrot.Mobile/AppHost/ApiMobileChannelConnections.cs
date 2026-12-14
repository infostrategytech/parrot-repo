using System.Net;
using System.Text.Json;
using Parrot.SharedComponents.Features.Channels;
using Parrot.Web.Features.Dashboard.Channels.Models;

namespace Parrot.Mobile.AppHost;

/// <summary>Reads workspace connections and disables a verified account without opening a provider's setup flow.</summary>
public sealed class ApiMobileChannelConnections(MobileApiSession api) : IChannelConnections
{
    private sealed record ListedAccounts(MobileApiSessionData Session, IReadOnlyList<BusinessChannel> Channels);
    private ListedAccounts? _listed;

    public bool Available => true;
    public bool CanSetUp => false;

    public async Task<IReadOnlyList<BusinessChannel>> ListAsync(CancellationToken cancellationToken = default)
    {
        var session = api.Current ?? throw new InvalidOperationException("Sign in to check your channels.");
        _listed = null;
        var directory = await ReadDirectoryAsync(session, cancellationToken);
        var visible = directory
            .Select(row => (row.Id, Channel: Platform(row.Channel)))
            .Where(row => row.Id != Guid.Empty && row.Channel is not null)
            .DistinctBy(row => row.Id)
            .OrderBy(row => row.Channel)
            .ToList();

        var whatsAppRequest = visible.Any(row => row.Channel == ChannelId.Whatsapp)
            ? ReadProviderAsync<List<WhatsAppRow>>("api/whatsapp/connections", session, cancellationToken)
            : Task.FromResult<List<WhatsAppRow>?>(null);
        var tikTokRequest = visible.Any(row => row.Channel == ChannelId.TikTok)
            ? ReadProviderAsync<TikTokRow>("api/tiktok/setup", session, cancellationToken)
            : Task.FromResult<TikTokRow?>(null);
        // Instagram and Facebook's setup reads create a connection when the workspace has none, so they're asked only
        // when the directory already lists one (the web asks every time its Channels page opens).
        var instagramRequest = visible.Any(row => row.Channel == ChannelId.Instagram)
            ? ReadProviderAsync<InstagramRow>("api/instagram/setup", session, cancellationToken)
            : Task.FromResult<InstagramRow?>(null);
        var facebookRequest = visible.Any(row => row.Channel == ChannelId.Facebook)
            ? ReadProviderAsync<FacebookRow>("api/facebook/setup", session, cancellationToken)
            : Task.FromResult<FacebookRow?>(null);
        await Task.WhenAll(whatsAppRequest, tikTokRequest, instagramRequest, facebookRequest);
        var whatsApp = await whatsAppRequest;
        var tikTok = await tikTokRequest;
        var instagram = await instagramRequest;
        var facebook = await facebookRequest;
        EnsureSameSession(session, cancellationToken);

        var channels = visible.Select(row =>
        {
            var platform = row.Channel!.Value;
            var (name, description) = PlatformLabel(platform);
            var model = new BusinessChannel
            {
                Id = platform,
                ConnectionId = row.Id,
                Name = name,
                Description = description,
                Status = ChannelStatus.StatusUnavailable,
                Setup = new(),
            };

            // Presence in the directory doesn't mean a channel is active. Only use detail for
            // the exact IDs the workspace directory said this person is allowed to see.
            if (platform == ChannelId.Whatsapp && whatsApp?.Find(account => account.Id == row.Id) is { } wa)
            {
                return model with
                {
                    AccountName = AccountLabel(wa.DisplayPhoneNumber) ?? AccountLabel(wa.Name),
                    Status = WhatsAppStatus(wa),
                };
            }

            if (platform == ChannelId.TikTok && tikTok?.Authorized is not null)
            {
                // TikTok's safe read only returns the active setup. Other saved IDs are old, disabled rows.
                if (tikTok.ConnectionId != row.Id)
                    return model with { Status = ChannelStatus.Disconnected };

                return model with
                {
                    AccountName = AccountLabel(tikTok.DisplayName),
                    Status = TikTokStatus(tikTok),
                };
            }

            // Instagram and Facebook as the web decides (ChannelsState): connected once the account is saved and Meta
            // verified the webhook; Instagram needs attention when its token lapsed. The setup read only returns the
            // active connection; other saved ids are old, disabled ones.
            if (platform == ChannelId.Instagram && instagram is not null)
            {
                if (instagram.ConnectionId != row.Id) return model with { Status = ChannelStatus.Disconnected };
                var connected = instagram.WebhookVerified && instagram.HasAccessToken && !string.IsNullOrEmpty(instagram.AccountId);
                return model with
                {
                    AccountName = string.IsNullOrEmpty(instagram.Username) ? null : "@" + instagram.Username,
                    Status = connected && instagram.NeedsNewToken ? ChannelStatus.NeedsAttention : connected ? ChannelStatus.Connected : ChannelStatus.NotConnected,
                };
            }
            if (platform == ChannelId.Facebook && facebook is not null)
            {
                if (facebook.ConnectionId != row.Id) return model with { Status = ChannelStatus.Disconnected };
                var connected = facebook.WebhookVerified && facebook.HasAccessToken && !string.IsNullOrEmpty(facebook.PageId);
                return model with
                {
                    AccountName = AccountLabel(facebook.PageName),
                    Status = connected ? ChannelStatus.Connected : ChannelStatus.NotConnected,
                };
            }
            return model;
        }).ToList();
        _listed = new(session, channels);
        return channels;
    }

    private async Task<List<ConnectionRow>> ReadDirectoryAsync(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        EnsureSameSession(session, cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var directory = await api.RequestAsync<List<ConnectionRow>>(HttpMethod.Get, "api/connections", null, timeout.Token);
            EnsureSameSession(session, cancellationToken);
            return directory;
        }
        catch (JsonException ex)
        {
            throw new HttpRequestException("Couldn't read the channel list.", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && ReferenceEquals(api.Current, session))
        {
            throw new HttpRequestException("Couldn't check your channels in time.", ex);
        }
    }

    private async Task<T?> ReadProviderAsync<T>(string path, MobileApiSessionData session, CancellationToken cancellationToken) where T : class
    {
        EnsureSameSession(session, cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            return await api.RequestAsync<T>(HttpMethod.Get, path, null, timeout.Token);
        }
        catch (HttpRequestException ex) when (ex.StatusCode != HttpStatusCode.Unauthorized) { return null; }
        catch (JsonException) { return null; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
    }

    private void EnsureSameSession(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, session))
            throw new OperationCanceledException("The active workspace or session changed.");
    }

    private static ChannelId? Platform(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "whatsapp" => ChannelId.Whatsapp,
        "instagram" => ChannelId.Instagram,
        "facebook" => ChannelId.Facebook,
        "tiktok" => ChannelId.TikTok,
        "x" => ChannelId.X,
        _ => null,
    };

    private static (string Name, string Description) PlatformLabel(ChannelId platform) => platform switch
    {
        ChannelId.Whatsapp => ("WhatsApp", "WhatsApp Business"),
        ChannelId.Instagram => ("Instagram", "Instagram messages"),
        ChannelId.Facebook => ("Facebook", "Messenger conversations"),
        ChannelId.TikTok => ("TikTok", "TikTok messages"),
        _ => ("X", "Direct messages"),
    };

    private static string? AccountLabel(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static ChannelStatus WhatsAppStatus(WhatsAppRow account) =>
        account.DisabledAt is not null ? ChannelStatus.Disconnected
        : account.SetupStatus == "receiving-configured" || account.FirstMessageReceivedAt is not null ? ChannelStatus.Connected
        : !string.IsNullOrWhiteSpace(account.SetupStatus) ? ChannelStatus.NotConnected : ChannelStatus.StatusUnavailable;

    private static ChannelStatus TikTokStatus(TikTokRow account) =>
        account.Authorized == true ? account.NeedsReauthorization ? ChannelStatus.NeedsAttention : ChannelStatus.Connected
        : account.Authorized == false ? ChannelStatus.NotConnected : ChannelStatus.StatusUnavailable;

    private static bool HasDisconnectPermission(MobileApiSessionData session) =>
        string.Equals(session.Role, "Owner", StringComparison.OrdinalIgnoreCase) ||
        (session.Permissions?.Contains("channels.disconnect", StringComparer.Ordinal) ?? false);

    public bool CanDisconnect(BusinessChannel channel) =>
        _listed is { } listed && ReferenceEquals(api.Current, listed.Session) && HasDisconnectPermission(listed.Session) &&
        channel.ConnectionId is { } id && id != Guid.Empty && listed.Channels.Any(item => ReferenceEquals(item, channel)) &&
        (channel.Id == ChannelId.Whatsapp && channel.Status == ChannelStatus.Connected ||
         channel.Id == ChannelId.TikTok && channel.Status is ChannelStatus.Connected or ChannelStatus.NeedsAttention);

    public async Task DisconnectAsync(BusinessChannel channel, CancellationToken cancellationToken = default)
    {
        if (_listed is not { } listed || !CanDisconnect(channel))
            throw new InvalidOperationException("This account can’t be disconnected from here.");

        var session = listed.Session;
        var id = channel.ConnectionId!.Value;
        // Revalidate visibility and the exact active account before making a change.
        var directory = await ReadDirectoryAsync(session, cancellationToken);
        if (!directory.Any(row => row.Id == id && Platform(row.Channel) == channel.Id))
            throw new HttpRequestException("This connection is no longer available.", null, HttpStatusCode.NotFound);

        var isActive = channel.Id == ChannelId.Whatsapp
            ? (await ReadProviderAsync<WhatsAppRow>($"api/whatsapp/connections/{id:D}", session, cancellationToken)) is { } wa &&
                wa.Id == id && WhatsAppStatus(wa) == ChannelStatus.Connected
            : (await ReadProviderAsync<TikTokRow>("api/tiktok/setup", session, cancellationToken)) is { } tt &&
                tt.ConnectionId == id && tt.Authorized == true;
        EnsureSameSession(session, cancellationToken);
        if (!isActive)
            throw new HttpRequestException("The active connection couldn’t be verified.", null, HttpStatusCode.Conflict);

        var path = channel.Id == ChannelId.Whatsapp ? $"api/whatsapp/connections/{id:D}/disable" : "api/tiktok/setup/disable";
        // Construct the request before the final session check, so a workspace switch cannot swap its credentials.
        using var request = api.Authorized(HttpMethod.Post, path);
        EnsureSameSession(session, cancellationToken);
        _listed = listed with { Channels = listed.Channels.Where(item => !ReferenceEquals(item, channel)).ToList() };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var response = await api.SendAsync(request, timeout.Token);
            EnsureSameSession(session, cancellationToken);
            response.EnsureSuccessStatusCode();
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && ReferenceEquals(api.Current, session))
        {
            throw new HttpRequestException("We couldn’t confirm the disconnect.", ex);
        }
    }

    private sealed record ConnectionRow(Guid Id, string? Channel);
    private sealed record WhatsAppRow(Guid Id, string? Name, string? DisplayPhoneNumber, string? SetupStatus, DateTimeOffset? FirstMessageReceivedAt, DateTimeOffset? DisabledAt);
    private sealed record TikTokRow(Guid? ConnectionId, bool? Authorized, string? DisplayName, bool NeedsReauthorization);
    private sealed record InstagramRow(Guid ConnectionId, bool WebhookVerified, string? AccountId, string? Username, bool HasAccessToken, bool NeedsNewToken);
    private sealed record FacebookRow(Guid ConnectionId, bool WebhookVerified, string? PageId, string? PageName, bool HasAccessToken);

    public Task<BusinessChannel> ConnectAsync(ChannelId channel, ChannelPath path, CancellationToken cancellationToken = default) => throw WebOnly();
    public Task<bool> CheckTestMessageAsync(ChannelId channel, CancellationToken cancellationToken = default) => throw WebOnly();
    public Task ForgetSetupAsync(ChannelId channel, CancellationToken cancellationToken = default) => throw WebOnly();
    private static NotSupportedException WebOnly() => new("Manage your channels on the web.");
}
