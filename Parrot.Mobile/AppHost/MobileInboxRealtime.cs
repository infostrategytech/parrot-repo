using Microsoft.AspNetCore.SignalR.Client;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.AppHost;

public enum MobileInboxSignalKind { Refresh, Message, Receipts, Media, Agent }

/// <summary>A push invalidates existing API data. It never makes a message, media link or count authoritative.</summary>
public sealed record MobileInboxSignal(string Workspace, MobileInboxSignalKind Kind, Guid? Connection = null, string? Sender = null)
{
    public bool Concerns(string workspace, InboxConversationKey key) =>
        Workspace == workspace && (Connection is null || Connection == key.ConnectionId) && (Sender is null || Sender == key.Sender);
}

public interface IMobileInboxRealtime
{
    bool Foreground { get; }
    bool Connected(string workspace);
    event Action<MobileInboxSignal>? Signal;
    event Action<string>? QueueChanged;
    /// <summary>A teammate's question about a task was asked, answered or closed, or pushes may have been missed.</summary>
    event Action<string>? TasksChanged;
}

/// <summary>The API told this phone's open app that the person's notifications in the workspace changed.</summary>
public interface IMobileNotificationSignals
{
    /// <summary>The workspace whose notifications changed, or that should be read again after a gap.</summary>
    event Action<string>? NotificationsChanged;
}

/// <summary>One authenticated messaging connection per foreground app and token. No background notification registration.</summary>
public sealed class MobileInboxRealtime : IMobileInboxRealtime, IMobileNotificationSignals, IAsyncDisposable
{
    private static readonly TimeSpan[] Retry = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(30)];
    private readonly MobileApiSession _api;
    private readonly MobileHostState _host;
    private readonly Uri _url;
    private readonly object _gate = new();
    private CancellationTokenSource? _lifetime;
    private Task _loop = Task.CompletedTask;
    private MobileApiSessionData? _connected;
    private bool _disposed;
    public event Action<MobileInboxSignal>? Signal;
    public event Action<string>? QueueChanged;
    public event Action<string>? TasksChanged;
    public event Action<string>? NotificationsChanged;

    public MobileInboxRealtime(MobileApiSession api, MobileHostState host)
    {
        _api = api; _host = host;
        _url = new Uri(api.Http.BaseAddress ?? MobileBackend.Address, "hubs/messaging");
        _api.Changed += Reconcile;
        _host.ForegroundChanged += ForegroundChanged;
        Reconcile();
    }

    public bool Foreground => _host.Foreground;
    public bool Connected(string workspace)
    {
        var current = Volatile.Read(ref _connected);
        return current is not null && current.CurrentWorkspaceId == workspace && Foreground && ReferenceEquals(_api.Current, current);
    }
    private void ForegroundChanged(bool _) => Reconcile();
    private void Reconcile()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _lifetime?.Cancel();
            Volatile.Write(ref _connected, null);
            var previous = _loop;
            if (Foreground && _api.Current is { } session && session.Expiry > DateTimeOffset.UtcNow)
            {
                var lifetime = new CancellationTokenSource();
                var remaining = session.Expiry - DateTimeOffset.UtcNow;
                if (remaining.TotalDays < 49) lifetime.CancelAfter(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero);
                _lifetime = lifetime;
                // Wait for the previous workspace's connection to close before opening another.
                _loop = RunAfterAsync(previous, lifetime, session);
            }
            else _lifetime = null;
        }
    }

    private async Task RunAfterAsync(Task previous, CancellationTokenSource lifetime, MobileApiSessionData session)
    {
        await Task.Yield(); // Start after the session/host event returns.
        try
        {
            await previous;
            await RunAsync(session, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_lifetime, lifetime)) _lifetime = null;
                lifetime.Dispose();
            }
        }
    }

    private async Task RunAsync(MobileApiSessionData session, CancellationToken token)
    {
        var attempt = 0;
        var lastCatchUp = DateTimeOffset.UtcNow;
        while (!token.IsCancellationRequested && session.Expiry > DateTimeOffset.UtcNow)
        {
            try
            {
                await using var connection = new HubConnectionBuilder()
                    .WithUrl(_url, options => options.AccessTokenProvider = () => Task.FromResult<string?>(
                        Current(session, token) ? session.Token : null))
                    .Build();
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
                connection.On<MessageSignal>("messagePersisted", message =>
                {
                    if (message.ConnectionId is not { } id || id == Guid.Empty ||
                        (message.WorkspaceId is not null && message.WorkspaceId != session.CurrentWorkspaceId)) return;
                    var customer = message.Outgoing ? message.Receiver : message.Sender;
                    if (!string.IsNullOrWhiteSpace(customer)) Publish(session, token, MobileInboxSignalKind.Message, id, customer);
                });
                connection.On<ThreadSignal>("receiptsChanged", receipt =>
                {
                    if (receipt.ConnectionId != Guid.Empty) Publish(session, token, MobileInboxSignalKind.Receipts, receipt.ConnectionId, receipt.Customer);
                });
                connection.On<ThreadSignal>("mediaChanged", media =>
                {
                    if (media.ConnectionId != Guid.Empty && !string.IsNullOrWhiteSpace(media.Customer))
                        Publish(session, token, MobileInboxSignalKind.Media, media.ConnectionId, media.Customer);
                });
                // The agent's event is scoped by the server, but its key isn't the Inbox's connection/sender tuple.
                connection.On<AgentSignal>("agentActivity", _ => Publish(session, token, MobileInboxSignalKind.Agent));
                // Sent only to the asker, the person asked and the owner; it names the task, never the text.
                connection.On<TaskQuestionSignal>("taskQuestionChanged", _ => TasksCatchUp(session, token));
                // Sent only to the person whose notifications changed; it carries nothing.
                connection.On(Parrot.Web.Features.Notifications.NotificationApi.ChangedMethod, () => NotificationsCatchUp(session, token));
                await connection.StartAsync(token);
                if (!Current(session, token)) return;
                Volatile.Write(ref _connected, session);
                Publish(session, token, MobileInboxSignalKind.Refresh);
                TasksCatchUp(session, token);
                // Back on screen or reconnected: whatever changed meanwhile was missed live.
                NotificationsCatchUp(session, token);
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(token);
                var beat = HeartbeatAsync(connection, () => QueueCatchUp(session, token), heartbeat.Token);
                try { await Task.WhenAny(closed.Task, beat).WaitAsync(token); }
                finally
                {
                    Volatile.Write(ref _connected, null);
                    await heartbeat.CancelAsync();
                    await beat;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // The HTTP fallback keeps the Inbox usable. Don't log a token, URL or message.
            }
            if (DateTimeOffset.UtcNow - lastCatchUp >= TimeSpan.FromSeconds(15))
            { QueueCatchUp(session, token); lastCatchUp = DateTimeOffset.UtcNow; }
            await Task.Delay(Retry[Math.Min(attempt++, Retry.Length - 1)], token);
        }
    }

    private static async Task HeartbeatAsync(HubConnection connection, Action catchUp, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        try
        {
            var beats = 0;
            while (await timer.WaitForNextTickAsync(token) && connection.State == HubConnectionState.Connected)
            {
                await connection.InvokeAsync("Heartbeat", token).WaitAsync(TimeSpan.FromSeconds(10), token);
                if (++beats % 3 == 0) catchUp();
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    private bool Current(MobileApiSessionData session, CancellationToken token) =>
        !token.IsCancellationRequested && Foreground && session.Expiry > DateTimeOffset.UtcNow && ReferenceEquals(_api.Current, session);
    private void QueueCatchUp(MobileApiSessionData session, CancellationToken token)
    { if (Current(session, token)) QueueChanged?.Invoke(session.CurrentWorkspaceId); }
    private void TasksCatchUp(MobileApiSessionData session, CancellationToken token)
    { if (Current(session, token)) TasksChanged?.Invoke(session.CurrentWorkspaceId); }
    private void NotificationsCatchUp(MobileApiSessionData session, CancellationToken token)
    { if (Current(session, token)) NotificationsChanged?.Invoke(session.CurrentWorkspaceId); }
    private void Publish(MobileApiSessionData session, CancellationToken token, MobileInboxSignalKind kind, Guid? connection = null, string? sender = null)
    {
        if (!Current(session, token)) return;
        Signal?.Invoke(new(session.CurrentWorkspaceId, kind, connection, sender));
        if (kind is MobileInboxSignalKind.Refresh or MobileInboxSignalKind.Message or MobileInboxSignalKind.Agent)
            QueueChanged?.Invoke(session.CurrentWorkspaceId);
    }

    public async ValueTask DisposeAsync()
    {
        Task loop;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _api.Changed -= Reconcile; _host.ForegroundChanged -= ForegroundChanged;
            _lifetime?.Cancel(); loop = _loop;
        }
        await loop;
    }

    private sealed record MessageSignal(Guid? ConnectionId, string? WorkspaceId, bool Outgoing, string? Sender, string? Receiver);
    private sealed record ThreadSignal(Guid ConnectionId, string? Customer);
    private sealed record AgentSignal(string? Type);
    private sealed record TaskQuestionSignal(Guid QuestionId, int TaskNumber);
}
