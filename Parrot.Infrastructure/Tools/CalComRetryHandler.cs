using System.Diagnostics;
using System.Net;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Under both Cal.com clients: tries a call again when Cal.com is busy, and records every call on the Parrot.Tools
/// meter. A rate limit (429, at 120 calls a minute per token) means Cal.com did nothing, so any call is tried again,
/// after Retry-After up to a cap. A 5xx or no answer may come after Cal.com acted, so only reads and cancelling (which
/// changes nothing the second time) are tried again: never a booking or a move (no idempotency key), nor a token call
/// (a refresh spends the token it sends, and a sign-in code works once).
/// </summary>
public sealed class CalComRetryHandler : DelegatingHandler
{
    private static readonly TimeSpan[] Waits = [TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500)];
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<TimeSpan> _waits;

    public CalComRetryHandler()
        : this(Waits)
    {
    }

    /// <summary>For tests: how long to wait before each retry; as many retries as waits.</summary>
    public CalComRetryHandler(IReadOnlyList<TimeSpan> waits) => _waits = waits;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string operation = Operation(request);
        bool safeToRepeat = request.Method == HttpMethod.Get || operation == "cancel_booking";
        KeyValuePair<string, object?> operationTag = new("operation", operation);
        long started = Stopwatch.GetTimestamp();
        string outcome = "network_error";
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                HttpResponseMessage? response = null;
                outcome = "network_error";
                try
                {
                    response = await base.SendAsync(request, cancellationToken);
                    outcome = Outcome(response);
                }
                catch (HttpRequestException) when (attempt < _waits.Count && safeToRepeat)
                {
                    // Tried again below.
                }

                bool retries = outcome == "rate_limited" || (safeToRepeat && outcome is "server_error" or "network_error");
                if (response is not null && !retries)
                {
                    return response;
                }

                if (attempt >= _waits.Count || !retries)
                {
                    // Out of tries: hand back Cal.com's last answer for the client to read.
                    return response ?? throw new HttpRequestException("Cal.com couldn't be reached.");
                }

                TimeSpan? retryAfter = response?.Headers.RetryAfter?.Delta;
                response?.Dispose();
                ToolMetrics.CalComRetries.Add(1, operationTag);
                TimeSpan wait = retryAfter is { } asked && asked > TimeSpan.Zero ? (asked < LongestWait ? asked : LongestWait) : Jittered(_waits[attempt]);
                await Task.Delay(wait, cancellationToken);
            }
        }
        finally
        {
            ToolMetrics.CalComRequests.Add(1, operationTag, new KeyValuePair<string, object?>("outcome", outcome));
            ToolMetrics.CalComDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, operationTag);
        }
    }

    // Up to a quarter longer, so many requests retrying at once don't all land together.
    private static TimeSpan Jittered(TimeSpan wait) => wait == TimeSpan.Zero ? wait : wait + (wait * (Random.Shared.NextDouble() * 0.25));

    private static string Operation(HttpRequestMessage request)
    {
        string path = request.RequestUri?.AbsolutePath ?? string.Empty;
        bool get = request.Method == HttpMethod.Get;
        return path switch
        {
            _ when path.EndsWith("/oauth2/token", StringComparison.Ordinal) => "token",
            "/v2/me" => "me",
            "/v2/event-types" => "event_types",
            "/v2/slots" => "slots",
            "/v2/bookings" => get ? "list_bookings" : "create_booking",
            _ when path.EndsWith("/cancel", StringComparison.Ordinal) => "cancel_booking",
            _ when path.EndsWith("/reschedule", StringComparison.Ordinal) => "reschedule_booking",
            _ when path.StartsWith("/v2/bookings/", StringComparison.Ordinal) && get => "get_booking",
            _ => "other",
        };
    }

    private static string Outcome(HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;
        return status switch
        {
            >= 200 and < 300 => "ok",
            429 => "rate_limited",
            401 => "unauthorized",
            403 => "forbidden",
            404 => "not_found",
            >= 500 => "server_error",
            _ => response.StatusCode == HttpStatusCode.Conflict ? "conflict" : "bad_request",
        };
    }
}
