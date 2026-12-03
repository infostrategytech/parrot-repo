using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Parrot.Application.Messaging;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Payments;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Payments;

// The relay that takes queued payment events to payment.events, against a real database: each event goes once,
// as it was stored, keyed by its conversation; a failed publish is kept and retried later; a row another worker
// holds is left alone. Set PARROT_TEST_POSTGRES to a server whose user may create databases.
public sealed class PaymentEventRelayPostgresTests : IAsyncLifetime
{
    private const string Topic = "payment.events";

    private readonly string _database = "parrot_test_" + Guid.NewGuid().ToString("N");
    private readonly RecordingBus _bus = new();
    private DbContextOptions<ApplicationDbContext>? _options;

    public async Task InitializeAsync()
    {
        string? server = Environment.GetEnvironmentVariable("PARROT_TEST_POSTGRES");
        if (server is null) return;
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(server) { Database = _database }.ConnectionString).Options;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    private PaymentEventRelay Relay() => new(new Contexts(_options!), _bus, NullLogger<PaymentEventRelay>.Instance);

    private async Task<PaymentEventOutbox> QueueAsync(string key = "whatsapp:234801:234900", Action<PaymentEventOutbox>? change = null)
    {
        Guid order = Guid.NewGuid();
        string payload = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["event_id"] = PaymentEvents.EventId(order, PaymentEvents.Confirmed),
            ["type"] = "payment.confirmed",
            ["payload"] = new Dictionary<string, object> { ["order_id"] = order, ["customer_first_name"] = "Adá", ["total"] = 15000.00m },
        });
        PaymentEventOutbox row = new()
        {
            Id = PaymentEvents.EventId(order, PaymentEvents.Confirmed),
            WorkspaceId = "ws-1",
            OrderId = order,
            Type = PaymentEvents.Confirmed,
            Key = key,
            Payload = payload,
            CreatedAt = DateTime.UtcNow,
        };
        change?.Invoke(row);
        await using ApplicationDbContext db = new(_options!);
        db.PaymentEventOutbox.Add(row);
        await db.SaveChangesAsync();
        return row;
    }

    private async Task<PaymentEventOutbox> ReadAsync(Guid id)
    {
        await using ApplicationDbContext db = new(_options!);
        return await db.PaymentEventOutbox.AsNoTracking().SingleAsync(e => e.Id == id);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_queued_event_is_published_once_as_stored_and_marked()
    {
        PaymentEventOutbox row = await QueueAsync();

        Assert.Equal(1, await Relay().RelayOnceAsync(Topic, default));
        Assert.Equal(0, await Relay().RelayOnceAsync(Topic, default));

        (string topic, string? key, string value) = Assert.Single(_bus.Sent);
        Assert.Equal((Topic, "whatsapp:234801:234900"), (topic, key));
        Assert.True(JsonElement.DeepEquals(JsonDocument.Parse(row.Payload).RootElement, JsonDocument.Parse(value).RootElement));
        Assert.Contains("\"event_id\"", value);
        PaymentEventOutbox saved = await ReadAsync(row.Id);
        Assert.NotNull(saved.PublishedAt);
        Assert.Null(saved.LockedUntil);
        Assert.Null(saved.LastError);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_failed_publish_is_kept_with_its_reason_and_backed_off()
    {
        PaymentEventOutbox row = await QueueAsync();
        _bus.FailWith = "Broker: Unknown topic or partition";

        Assert.Equal(0, await Relay().RelayOnceAsync(Topic, default));

        PaymentEventOutbox saved = await ReadAsync(row.Id);
        Assert.Null(saved.PublishedAt);
        Assert.Equal(1, saved.AttemptCount);
        Assert.Equal("Broker: Unknown topic or partition", saved.LastError);
        Assert.InRange(saved.NextAttemptAt!.Value, DateTime.UtcNow.AddSeconds(20), DateTime.UtcNow.AddSeconds(40));

        // Not due yet: the next pass leaves it.
        _bus.FailWith = null;
        Assert.Equal(0, await Relay().RelayOnceAsync(Topic, default));
        Assert.Empty(_bus.Sent);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_due_retry_goes_and_clears_its_error()
    {
        PaymentEventOutbox row = await QueueAsync(change: r =>
        {
            r.AttemptCount = 2;
            r.LastError = "earlier failure";
            r.NextAttemptAt = DateTime.UtcNow.AddSeconds(-1);
        });

        Assert.Equal(1, await Relay().RelayOnceAsync(Topic, default));

        PaymentEventOutbox saved = await ReadAsync(row.Id);
        Assert.NotNull(saved.PublishedAt);
        Assert.Null(saved.LastError);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_row_another_worker_holds_is_left_alone_until_its_lease_runs_out()
    {
        PaymentEventOutbox held = await QueueAsync(change: r => r.LockedUntil = DateTime.UtcNow.AddSeconds(30));
        PaymentEventOutbox lapsed = await QueueAsync(change: r => r.LockedUntil = DateTime.UtcNow.AddSeconds(-1));

        Assert.Equal(1, await Relay().RelayOnceAsync(Topic, default));

        Assert.Null((await ReadAsync(held.Id)).PublishedAt);
        Assert.NotNull((await ReadAsync(lapsed.Id)).PublishedAt);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Workers_running_at_once_publish_each_event_once()
    {
        for (int i = 0; i < 20; i++) await QueueAsync(key: "k" + i);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Relay().RelayOnceAsync(Topic, default)));

        Assert.Equal(20, _bus.Sent.Count);
        Assert.Equal(20, _bus.Sent.Select(s => s.Key).Distinct().Count());
    }

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    // Serializes as the Kafka bus does, so the test sees what would go on the wire.
    private sealed class RecordingBus : IMessageBus
    {
        private readonly object _gate = new();

        public List<(string Topic, string? Key, string Value)> Sent { get; } = [];

        public string? FailWith { get; set; }

        public Task PublishAsync<TMessage>(string topic, string? key, TMessage message, CancellationToken cancellationToken = default)
        {
            if (FailWith is not null) throw new InvalidOperationException(FailWith);
            lock (_gate) Sent.Add((topic, key, JsonSerializer.Serialize(message, MessageJson.Options)));
            return Task.CompletedTask;
        }

        public Task SubscribeAsync<TMessage>(string topic, Func<TMessage, CancellationToken, Task> handler, SubscriptionOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task SubscribeKeyedAsync<TMessage>(string topic, Func<TMessage, CancellationToken, Task> handler, KeyedSubscriptionOptions options, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
