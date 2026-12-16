using System.Net;
using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The phone's bell from the API (GET api/notifications), for the person signed in and the workspace they're in, read
/// as the web reads it. Read again when the API says something changed (on the open app's live connection), when the
/// app comes back on screen, or when the person or workspace changes. One read serves the bell and the page.
/// </summary>
public sealed class ApiMobileNotificationFeed : INotificationFeed, IDisposable
{
    private readonly MobileApiSession _api;
    private readonly IMobileNotificationSignals? _signals;
    private readonly object _gate = new();
    private Task<IReadOnlyList<AppNotification>>? _read;
    private string? _readFor;

    public ApiMobileNotificationFeed(MobileApiSession api, IMobileNotificationSignals? signals = null)
    {
        (_api, _signals) = (api, signals);
        _api.Changed += OnSessionChanged;
        if (_signals is not null) _signals.NotificationsChanged += OnSignal;
    }

    public bool Available => true;

    public event Action? Changed;

    public Task<IReadOnlyList<AppNotification>> ReadAsync(CancellationToken ct = default)
    {
        string? account = _api.Current?.Account;
        lock (_gate)
        {
            if (_read is { IsFaulted: false, IsCanceled: false } read && _readFor == account) return read;
            _readFor = account;
            return _read = account is null ? Task.FromResult<IReadOnlyList<AppNotification>>([]) : FetchAsync();
        }
    }

    public async Task MarkReadAsync(string? id, CancellationToken ct = default)
    {
        try
        {
            await _api.SendOkAsync(HttpMethod.Post, id is null ? NotificationApi.ReadAllPath : NotificationApi.Read(id), null, ct);
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            // Gone, or another workspace's: nothing to mark here.
        }

        Forget();
    }

    private async Task<IReadOnlyList<AppNotification>> FetchAsync()
    {
        List<NotificationItem> items = await _api.RequestAsync<List<NotificationItem>>(HttpMethod.Get, NotificationApi.List(), null, CancellationToken.None);
        return [.. items.Select(NotificationApi.ToApp)];
    }

    private void OnSignal(string workspace)
    {
        if (_api.Current is { } session && session.CurrentWorkspaceId == workspace) Forget();
    }

    private void OnSessionChanged() => Forget();

    private void Forget()
    {
        lock (_gate) _read = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _api.Changed -= OnSessionChanged;
        if (_signals is not null) _signals.NotificationsChanged -= OnSignal;
    }
}
