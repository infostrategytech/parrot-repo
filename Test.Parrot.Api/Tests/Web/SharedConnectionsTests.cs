using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.Catalog;
using Parrot.Web.Services;
using Xunit;

namespace Test.Parrot.Api.Tests.Web;

/// <summary>
/// The web app's clients per circuit (the API, Omni-AI, the catalog) share one connection pool per service. A
/// circuit's end closes the client and handlers it made, never the shared pool another circuit is using.
/// </summary>
public class SharedConnectionsTests
{
    private sealed class Primary : HttpMessageHandler
    {
        public int Sent { get; private set; }
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Disposed, this);
            Sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    // Stands in for a circuit's own handler (progress bar, session expiry).
    private sealed class PerCircuit : DelegatingHandler
    {
        public bool Disposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task Circuits_share_one_pool_and_one_ending_leaves_it_for_the_rest()
    {
        int pools = 0;
        Primary primary = new();
        ServiceCollection services = new();
        services.AddHttpClient(SharedConnections.Api)
            .ConfigurePrimaryHttpMessageHandler(() => { pools++; return primary; })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        // As Program.cs registers the API client: a circuit's handlers in front of the shared pool.
        services.AddScoped(sp => new HttpClient(new PerCircuit { InnerHandler = SharedConnections.To(sp, SharedConnections.Api) })
        {
            BaseAddress = new Uri("http://api.test/"),
        });
        using ServiceProvider root = services.BuildServiceProvider();

        AsyncServiceScope first = root.CreateAsyncScope();
        HttpClient firstClient = first.ServiceProvider.GetRequiredService<HttpClient>();
        await firstClient.GetAsync("ping");
        await using AsyncServiceScope second = root.CreateAsyncScope();
        HttpClient secondClient = second.ServiceProvider.GetRequiredService<HttpClient>();

        // The first circuit ends: its client goes, the pool doesn't.
        await first.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => firstClient.GetAsync("ping"));
        Assert.False(primary.Disposed);

        Assert.Equal(HttpStatusCode.OK, (await secondClient.GetAsync("ping")).StatusCode);
        Assert.Equal((1, 2), (pools, primary.Sent));
    }

    [Fact]
    public void The_omni_ai_and_catalog_clients_close_what_their_circuit_made()
    {
        PerCircuit omni = new() { InnerHandler = new Primary() };
        PerCircuit streams = new() { InnerHandler = new Primary() };
        PerCircuit catalog = new() { InnerHandler = new Primary() };
        ServiceCollection services = new();
        services.AddScoped(_ => new OmniAiClient(new HttpClient(omni), new AuthState()));
        services.AddScoped(_ => new OmniAiStreams(new HttpClient(streams)));
        services.AddScoped<ICatalogStore>(_ => new ApiCatalogStore(new HttpClient(catalog), new AuthState()));
        using ServiceProvider root = services.BuildServiceProvider();

        using (IServiceScope circuit = root.CreateScope())
        {
            circuit.ServiceProvider.GetRequiredService<OmniAiClient>();
            circuit.ServiceProvider.GetRequiredService<OmniAiStreams>();
            circuit.ServiceProvider.GetRequiredService<ICatalogStore>();
            Assert.False(omni.Disposed || streams.Disposed || catalog.Disposed);
        }

        Assert.True(omni.Disposed && streams.Disposed && catalog.Disposed);
    }
}
