using System.Net;
using System.Text.Json;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Google, under ToolRetryHandler. Only what is safe to send twice is retried: refreshing a token, and an event (it
/// carries its own id). Swapping a sign-in code isn't: a code works once.
/// </summary>
public sealed class GoogleRetryPolicy() : ToolRetryPolicy(ToolMetrics.GoogleRequests, ToolMetrics.GoogleRetries, ToolMetrics.GoogleDuration)
{
    public override IReadOnlyList<TimeSpan> Waits { get; } = [TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(1200)];

    public override string Operation(HttpRequestMessage request)
    {
        string path = request.RequestUri?.AbsolutePath ?? string.Empty;
        return path switch
        {
            "/token" => "token",
            _ when path.Contains("/events", StringComparison.Ordinal) => request.Method == HttpMethod.Get ? "get_event" : "insert_event",
            _ => "other",
        };
    }

    public override async Task<RetryWhen> RetryWhenAsync(HttpRequestMessage request, string operation) =>
        operation == "token" && request.Content is not null
        && (await request.Content.ReadAsStringAsync()).Contains("grant_type=authorization_code", StringComparison.Ordinal)
            ? RetryWhen.Never
            : RetryWhen.Busy;

    public override async Task<string> OutcomeAsync(HttpResponseMessage response, CancellationToken ct)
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
