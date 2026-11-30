using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Under both Google clients: tries a call again when Google says it's busy (429, a rate limit, 5xx) or can't be
/// reached, waiting a little longer each time (or as long as Retry-After says, up to a cap), and records every call on
/// the Parrot.Tools meter. Only what is safe to send twice is retried: refreshing a token, and an event (it carries its
/// own id). Swapping a sign-in code isn't: a code works once. Anything else (a refusal, a bad request) is returned at once.
/// </summary>
public sealed class GoogleRetryHandler : DelegatingHandler
{
    private static readonly TimeSpan[] Waits = [TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1200)];
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(3);

    private readonly IReadOnlyList<TimeSpan> _waits;

    public GoogleRetryHandler()
        : this(Waits)
    {
    }

    /// <summary>For tests: how long to wait before each retry; as many retries as waits.</summary>
    public GoogleRetryHandler(IReadOnlyList<TimeSpan> waits) => _waits = waits;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string operation = Operation(request);
        int retries = await IsCodeExchangeAsync(request) ? 0 : _waits.Count;
        KeyValuePair<string, object?> operationTag = new("operation", operation);
        long started = Stopwatch.GetTimestamp();
        string outcome = "network_error";
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                HttpResponseMessage? response = null;
                TimeSpan? retryAfter = null;
                outcome = "network_error";
                try
                {
                    response = await base.SendAsync(request, cancellationToken);
                    outcome = await OutcomeAsync(response, cancellationToken);
                    retryAfter = response.Headers.RetryAfter?.Delta;
                }
                catch (HttpRequestException) when (attempt < retries)
                {
                    // Tried again below.
                }

                if (response is not null && !Retries(outcome))
                {
                    return response;
                }

                if (attempt >= retries)
                {
                    // Out of tries: hand back Google's last answer for the client to read.
                    return response ?? throw new HttpRequestException("Google couldn't be reached.");
                }

                response?.Dispose();
                ToolMetrics.GoogleRetries.Add(1, operationTag);
                TimeSpan wait = retryAfter is { } asked && asked > TimeSpan.Zero ? (asked < LongestWait ? asked : LongestWait) : Jittered(_waits[attempt]);
                await Task.Delay(wait, cancellationToken);
            }
        }
        finally
        {
            ToolMetrics.GoogleRequests.Add(1, operationTag, new KeyValuePair<string, object?>("outcome", outcome));
            ToolMetrics.GoogleDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, operationTag);
        }
    }

    private static async Task<bool> IsCodeExchangeAsync(HttpRequestMessage request) =>
        request.RequestUri?.AbsolutePath == "/token" && request.Content is not null
        && (await request.Content.ReadAsStringAsync()).Contains("grant_type=authorization_code", StringComparison.Ordinal);

    private static bool Retries(string outcome) => outcome is "rate_limited" or "server_error" or "network_error";

    // Up to a quarter longer, so many instances retrying at once don't all land together.
    private static TimeSpan Jittered(TimeSpan wait) => wait == TimeSpan.Zero ? wait : wait + (wait * (Random.Shared.NextDouble() * 0.25));

    private static string Operation(HttpRequestMessage request)
    {
        string path = request.RequestUri?.AbsolutePath ?? string.Empty;
        return path switch
        {
            "/token" => "token",
            _ when path.Contains("/events", StringComparison.Ordinal) => request.Method == HttpMethod.Get ? "get_event" : "insert_event",
            _ => "other",
        };
    }

    private static async Task<string> OutcomeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        if (status is >= 200 and < 300)
        {
            return "ok";
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Conflict => "conflict",
            HttpStatusCode.TooManyRequests => "rate_limited",
            HttpStatusCode.Unauthorized => "unauthorized",
            // Google says "slow down" with a 403 too; only its reason tells it from "not allowed".
            HttpStatusCode.Forbidden => await IsRateLimitAsync(response, ct) ? "rate_limited" : "forbidden",
            _ when status >= 500 => "server_error",
            _ => "bad_request",
        };
    }

    private static async Task<bool> IsRateLimitAsync(HttpResponseMessage response, CancellationToken ct)
    {
        // Buffered, so the client can still read the body afterwards.
        await response.Content.LoadIntoBufferAsync(ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        try
        {
            using JsonDocument body = JsonDocument.Parse(text);
            return body.RootElement.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Array && errors.GetArrayLength() > 0
                && errors[0].TryGetProperty("reason", out JsonElement reason)
                && reason.GetString() is "rateLimitExceeded" or "userRateLimitExceeded" or "quotaExceeded";
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
