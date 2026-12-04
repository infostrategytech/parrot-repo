using Parrot.SharedComponents.DesignSystem;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Mobile.AppHost;

/// <summary>One sample notification the preview can send, to try the banner, the lock screen and tap-to-open.</summary>
public sealed record MobileNotificationSample(NotificationType Type, string Label);

/// <summary>Sample data only: adds a notification as the API would, after a short wait so the phone can be locked.</summary>
public interface IMobileNotificationSamples
{
    IReadOnlyList<MobileNotificationSample> Samples { get; }
    Task SendAsync(NotificationType type, CancellationToken token = default);
}

/// <summary>Something new shown as a banner while yára is open: the row's words, and where it opens.</summary>
public sealed record MobileNotificationBannerItem(string Id, string Title, string? Detail, IconName Glyph, NotificationListTone Tone, string Route);

/// <summary>
/// What happens when something new arrives (designer, 25 November 2026). While yára is on screen, something that needs
/// you slides down as a banner (Settings' pop-ups choice; nothing in quiet hours; it's always in the bell). While it
/// isn't, the phone's own notifications take over: in the real app the API sends those; with sample data this posts
/// them on the phone, by the same rules, so they can be tried before the API is ready.
/// </summary>
public sealed class MobileNotificationDelivery(INotificationFeed feed, INotificationSettingsStore settings, IMobilePush push, MobileHostState host, bool postsOnPhone) : IDisposable
{
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _started, _disposed;
    private IReadOnlyList<AppNotification> _items = [];

    public event Action<MobileNotificationBannerItem>? Banner;
    /// <summary>The bell's counts changed: unread, and unread that needs you.</summary>
    public event Action? CountsChanged;
    /// <summary>The API (or sample data) has notifications; until then the bell keeps the shell's own count.</summary>
    public bool Live => feed.Available;
    public int Unread { get; private set; }
    public int UnreadNeedingYou { get; private set; }

    /// <summary>Starts listening; what's already there when the app opens is in the bell, not announced again.</summary>
    public async Task StartAsync()
    {
        if (_started || !feed.Available) return;
        _started = true;
        feed.Changed += OnChanged;
        await ReadAsync(announce: false);
    }

    private void OnChanged() => _ = ReadAsync(announce: true);

    /// <summary>A banner tapped: seen, as opening it from the bell is.</summary>
    public Task MarkReadAsync(string id) => feed.MarkReadAsync(id);

    private async Task ReadAsync(bool announce)
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            var items = await feed.ReadAsync();
            var before = _items;
            _items = items;
            var cards = NotificationProjection.Build(items);
            Unread = cards.Count(card => card.Unread);
            UnreadNeedingYou = NotificationViews.UnreadNeedingYou(cards);
            CountsChanged?.Invoke();
            var arrived = NotificationDelivery.Arrived(items, _known);
            if (!announce) return;
            var choices = await settings.ReadAsync();
            var now = DateTimeOffset.UtcNow;
            foreach (var item in arrived)
            {
                if (host.Foreground)
                {
                    if (NotificationDelivery.PopsUp(choices, item) && !NotificationDelivery.Quiet(choices, now, TimeZoneInfo.Local)) Banner?.Invoke(BannerFor(item));
                }
                else if (postsOnPhone && NotificationPush.Sends(item.Type, choices, now, TimeZoneInfo.Local))
                    await push.ShowAsync(MessageFor(item.Type, items));
            }
            if (postsOnPhone) await ClearHandledAsync(before, items);
        }
        catch (HttpRequestException) { }
        // Delivery must never take the app down: a failure here leaves the item in the bell.
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException) { }
        finally { _gate.Release(); }
    }

    /// <summary>The phone's notification for a type: one per type, with how many are waiting, opening their page.</summary>
    public static MobilePushMessage MessageFor(NotificationType type, IReadOnlyList<AppNotification> items)
    {
        var waiting = items.Where(item => item.Type == type && item.Unread && item.ResolvedAt is null).ToArray();
        var card = NotificationProjection.Build(waiting).FirstOrDefault();
        var count = Math.Max(1, waiting.Length);
        var href = count > 1 && card is not null ? NotificationCatalogue.Destination(card with { Items = waiting }) : waiting.FirstOrDefault()?.Href;
        var rule = NotificationPush.Rule(type);
        return new(rule?.Channel ?? PushChannel.NeedsYou, NotificationPush.GroupKey(type), NotificationPush.Headline(type, count), MobileNotificationLinks.Route(href), count,
            NotificationPush.Detail(waiting));
    }

    // Handled or read somewhere else: off the phone too, once none of that type is waiting.
    private async Task ClearHandledAsync(IReadOnlyList<AppNotification> before, IReadOnlyList<AppNotification> now)
    {
        var waitingBefore = before.Where(item => item.Unread && item.ResolvedAt is null).Select(item => item.Type).ToHashSet();
        var waitingNow = now.Where(item => item.Unread && item.ResolvedAt is null).Select(item => item.Type).ToHashSet();
        foreach (var type in waitingBefore.Except(waitingNow)) await push.ClearAsync(NotificationPush.GroupKey(type));
    }

    private static MobileNotificationBannerItem BannerFor(AppNotification item)
    {
        var row = NotificationDisplay.Rows([new NotificationCard(item.Id, [item])], false, DateTimeOffset.UtcNow)[0];
        return new(item.Id, row.Title, row.Detail, row.Glyph, row.Tone, MobileNotificationLinks.Route(item.Href));
    }

    public void Dispose()
    {
        _disposed = true;
        if (_started) feed.Changed -= OnChanged;
    }
}
