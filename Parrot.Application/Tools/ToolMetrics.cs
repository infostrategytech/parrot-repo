using System.Diagnostics.Metrics;

namespace Parrot.Application.Tools;

/// <summary>
/// The tools' metrics, on one meter, "Parrot.Tools", exposed on the API's /metrics. Every label comes from a small
/// fixed set: never a workspace, account, token or event detail.
/// </summary>
public static class ToolMetrics
{
    public const string MeterName = "Parrot.Tools";

    // The private fields come first: static fields initialise in declaration order.
    private static readonly Meter Meter = new(MeterName);

    private static readonly InstrumentAdvice<double> Seconds = new()
    {
        HistogramBucketBoundaries = [0.05, 0.1, 0.25, 0.5, 1, 2, 4, 8, 15],
    };

    // operation: token, insert_event, get_event. outcome: ok, conflict, rate_limited, server_error,
    // network_error, unauthorized, forbidden, bad_request.
    public static readonly Counter<long> GoogleRequests = Meter.CreateCounter<long>(
        "google_api_requests_total", description: "Calls to Google, by operation and how the last try ended.");

    public static readonly Counter<long> GoogleRetries = Meter.CreateCounter<long>(
        "google_api_retries_total", description: "Tries made again after Google was busy or unreachable, by operation.");

    public static readonly Histogram<double> GoogleDuration = Meter.CreateHistogram<double>(
        "google_api_request_duration_seconds", unit: "s", description: "Time for a call to Google, retries included, by operation.", advice: Seconds);

    // source: cache, refreshed.
    public static readonly Counter<long> AccessTokens = Meter.CreateCounter<long>(
        "google_access_tokens_total", description: "Access tokens handed out, by whether they came from the cache or a refresh.");

    // outcome: added, repeated, not_connected, needs_reconnect, google_busy, google_refused.
    public static readonly Counter<long> CalendarEvents = Meter.CreateCounter<long>(
        "calendar_events_total", description: "Requests to add an event from a conversation, by outcome.");

    public static readonly Counter<long> NeedsAttention = Meter.CreateCounter<long>(
        "tool_connections_needing_attention_total", description: "Connections marked for reconnecting because the provider stopped accepting them.");

    public static void CalendarEvent(string outcome) => CalendarEvents.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
}
