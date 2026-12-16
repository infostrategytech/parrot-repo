using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;
using Parrot.Web.Services.Realtime;

namespace Parrot.Web.Features.Notifications;

/// <summary>
/// The bell from the API (GET api/notifications), for the person signed in and the workspace they're in. When the
/// API says their notifications changed (notificationsChanged on the hub), or the connection comes back after a gap,
/// the bell, the page and the pop-ups read again. One read serves them all until something changes.
/// </summary>
public sealed class ApiNotificationFeed : INotificationFeed, IDisposable
{
    private readonly HttpClient _http;
    private readonly AuthState _auth;
    private readonly RealtimeClient _realtime;
    private readonly object _gate = new();
    private Task<IReadOnlyList<AppNotification>>? _read;

    public ApiNotificationFeed(HttpClient http, AuthState auth, RealtimeClient realtime)
    {
        (_http, _auth, _realtime) = (http, auth, realtime);
        realtime.NotificationsChanged += OnChangedAsync;
        realtime.Reconnected += OnChangedAsync;
    }

    public bool Available => true;

    public event Action? Changed;

    public Task<IReadOnlyList<AppNotification>> ReadAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_read is { IsFaulted: false, IsCanceled: false } read) return read;
            return _read = FetchAsync();
        }
    }

    public async Task MarkReadAsync(string? id, CancellationToken ct = default)
    {
        string path = id is null ? NotificationApi.ReadAllPath : NotificationApi.Read(id);
        try
        {
            using HttpResponseMessage response = await SendAsync(HttpMethod.Post, path, ct);
            await response.EnsureApiSuccessAsync();
        }
        catch (ApiException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            // Gone, or another workspace's: nothing to mark here.
        }

        Forget();
    }

    private async Task<IReadOnlyList<AppNotification>> FetchAsync()
    {
        if (!_auth.IsAuthenticated) return [];
        using HttpResponseMessage response = await SendAsync(HttpMethod.Get, NotificationApi.List(), CancellationToken.None);
        await response.EnsureApiSuccessAsync();
        List<NotificationItem> items = await response.Content.ReadFromJsonAsync<List<NotificationItem>>() ?? [];
        return [.. items.Select(NotificationApi.ToApp)];
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, CancellationToken ct)
    {
        string token = _auth.IsAuthenticated ? _auth.CurrentUser!.Token : throw new HttpRequestException("Sign in to see notifications.");
        using HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await _http.SendAsync(request, ct);
    }

    private Task OnChangedAsync()
    {
        Forget();
        return Task.CompletedTask;
    }

    private void Forget()
    {
        lock (_gate) _read = null;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _realtime.NotificationsChanged -= OnChangedAsync;
        _realtime.Reconnected -= OnChangedAsync;
    }
}
