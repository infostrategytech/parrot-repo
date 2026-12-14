using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Parrot.Infrastructure.Tools;

/// <summary>When a call may be sent again.</summary>
public enum RetryWhen
{
    /// <summary>Never: even a rate limit isn't tried again (a sign-in code works once).</summary>
    Never,

    /// <summary>Only after a rate limit, which means the provider did nothing; never after a busy answer or none,
    /// which may come after it acted.</summary>
    RateLimited,

    /// <summary>After a rate limit, a busy answer (5xx) or no answer: sending it twice can't do anything twice.</summary>
    Busy,
}

/// <summary>
/// What differs between tools under ToolRetryHandler: how long to wait, what each call is called on the metrics,
/// how an answer is read, and when a call may be sent again.
/// </summary>
public abstract class ToolRetryPolicy(Counter<long> requests, Counter<long> retries, Histogram<double> duration)
{
    /// <summary>How long to wait before each retry; as many retries as waits.</summary>
    public abstract IReadOnlyList<TimeSpan> Waits { get; }

    /// <summary>The call's name on the metrics, from a small fixed set.</summary>
    public abstract string Operation(HttpRequestMessage request);

    /// <summary>How the answer ended, from a small fixed set that includes "ok", "rate_limited" and "server_error".</summary>
    public abstract Task<string> OutcomeAsync(HttpResponseMessage response, CancellationToken ct);

    public abstract Task<RetryWhen> RetryWhenAsync(HttpRequestMessage request, string operation);

    internal Counter<long> Requests { get; } = requests;

    internal Counter<long> Retries { get; } = retries;

    internal Histogram<double> Duration { get; } = duration;
}

/// <summary>
/// Under a tool's HTTP clients: tries a call again when the provider is rate-limiting or busy and the tool's policy
/// says that's safe, waiting a little longer each time (or as long as Retry-After says, up to a cap), and records
/// every call on the Parrot.Tools meter. Anything else (a refusal, a bad request) is returned at once, and after the
/// last try the client gets the provider's own answer to read.
/// </summary>
public sealed class ToolRetryHandler(ToolRetryPolicy policy, IReadOnlyList<TimeSpan>? waits = null) : DelegatingHandler
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<TimeSpan> _waits = waits ?? policy.Waits;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string operation = policy.Operation(request);
        RetryWhen when = await policy.RetryWhenAsync(request, operation);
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
                    outcome = await policy.OutcomeAsync(response, cancellationToken);
                }
                catch (HttpRequestException) when (attempt < _waits.Count && Retries(when, "network_error"))
                {
                    // Tried again below.
                }

                if (response is not null && (attempt >= _waits.Count || !Retries(when, outcome)))
                {
                    // Done, or out of tries: hand back the provider's answer for the client to read.
                    return response;
                }

                TimeSpan? retryAfter = response?.Headers.RetryAfter?.Delta;
                response?.Dispose();
                policy.Retries.Add(1, operationTag);
                TimeSpan wait = retryAfter is { } asked && asked > TimeSpan.Zero ? (asked < LongestWait ? asked : LongestWait) : Jittered(_waits[attempt]);
                await Task.Delay(wait, cancellationToken);
            }
        }
        finally
        {
            policy.Requests.Add(1, operationTag, new KeyValuePair<string, object?>("outcome", outcome));
            policy.Duration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, operationTag);
        }
    }

    private static bool Retries(RetryWhen when, string outcome) => outcome switch
    {
        "rate_limited" => when is RetryWhen.RateLimited or RetryWhen.Busy,
        "server_error" or "network_error" => when == RetryWhen.Busy,
        _ => false,
    };

    // Up to a quarter longer, so many requests retrying at once don't all land together.
    private static TimeSpan Jittered(TimeSpan wait) => wait == TimeSpan.Zero ? wait : wait + (wait * (Random.Shared.NextDouble() * 0.25));
}
