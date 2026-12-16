using System.Net;
using Parrot.Application.Tools;

namespace Parrot.Infrastructure.Tools;

/// <summary>
/// Cal.com, under ToolRetryHandler. A rate limit (429, at 120 calls a minute per token) means Cal.com did nothing, so
/// any call is tried again. A 5xx or no answer may come after Cal.com acted, so only reads and cancelling (which
/// changes nothing the second time) are tried again: never a booking or a move (no idempotency key), nor a token call
/// (a refresh spends the token it sends, and a sign-in code works once).
/// </summary>
public sealed class CalComRetryPolicy() : ToolRetryPolicy(ToolMetrics.CalComRequests, ToolMetrics.CalComRetries, ToolMetrics.CalComDuration)
{
    public override IReadOnlyList<TimeSpan> Waits { get; } = [TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500)];

    public override string Operation(HttpRequestMessage request)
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

    public override Task<RetryWhen> RetryWhenAsync(HttpRequestMessage request, string operation) =>
        Task.FromResult(request.Method == HttpMethod.Get || operation == "cancel_booking" ? RetryWhen.Busy : RetryWhen.RateLimited);

    public override Task<string> OutcomeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        int status = (int)response.StatusCode;
        return Task.FromResult(status switch
        {
            >= 200 and < 300 => "ok",
            429 => "rate_limited",
            401 => "unauthorized",
            403 => "forbidden",
            404 => "not_found",
            >= 500 => "server_error",
            _ => response.StatusCode == HttpStatusCode.Conflict ? "conflict" : "bad_request",
        });
    }
}
