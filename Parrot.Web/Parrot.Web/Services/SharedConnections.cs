namespace Parrot.Web.Services;

/// <summary>
/// The app's shared connection pools (named clients on IHttpClientFactory), one per service called. A per-circuit
/// client puts its own handlers in front of <see cref="To"/>; the handler it gets is the factory's, which disposing
/// the client leaves alone, so a circuit's end closes only what the circuit made.
/// </summary>
public static class SharedConnections
{
    public const string Api = "pool:parrot-api";
    public const string OmniAi = "pool:omni-ai";
    public const string Catalog = "pool:catalog";

    public static HttpMessageHandler To(IServiceProvider services, string pool) =>
        services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(pool);
}
