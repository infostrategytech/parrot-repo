using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The wallet from the main API, as the web's WalletClient: GET api/payments/wallet and its transactions, GET
/// api/payments/orders/unconfirmed and POST api/payments/orders/{id}/confirm. Always the session's workspace; a
/// session that changes mid-read (a workspace switch) never shows its answer.
/// </summary>
public sealed class ApiMobileWallet(MobileApiSession api) : IMobileWallet
{
    public bool Available => api.Current is { NeedsWorkspaceSetup: false };

    public Task<MobileWalletBalance> ReadAsync(CancellationToken token) =>
        SendAsync<MobileWalletBalance>(HttpMethod.Get, "api/payments/wallet", token);

    public Task<MobileWalletEntries> EntriesAsync(int page, int pageSize, string? type, string? status, CancellationToken token)
    {
        var path = $"api/payments/wallet/transactions?page={Math.Max(1, page).ToString(CultureInfo.InvariantCulture)}&pageSize={Math.Clamp(pageSize, 1, 100).ToString(CultureInfo.InvariantCulture)}";
        if (!string.IsNullOrWhiteSpace(type)) path += "&type=" + Uri.EscapeDataString(type);
        if (!string.IsNullOrWhiteSpace(status)) path += "&status=" + Uri.EscapeDataString(status);
        return SendAsync<MobileWalletEntries>(HttpMethod.Get, path, token);
    }

    public async Task<IReadOnlyList<MobileWalletLink>> LinksAsync(CancellationToken token) =>
        await SendAsync<List<MobileWalletLink>>(HttpMethod.Get, "api/payments/orders/unconfirmed", token);

    public Task<MobileWalletCheck> CheckAsync(Guid orderId, CancellationToken token) =>
        SendAsync<MobileWalletCheck>(HttpMethod.Post, $"api/payments/orders/{orderId:D}/confirm", token);

    private async Task<T> SendAsync<T>(HttpMethod method, string path, CancellationToken token)
    {
        var session = api.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        using var request = api.Authorized(method, path);
        if (!ReferenceEquals(api.Current, session)) throw new OperationCanceledException("The workspace changed.");
        using var response = await api.SendAsync(request, token, session);
        if (!ReferenceEquals(api.Current, session)) throw new OperationCanceledException("The workspace changed.");
        if (response.StatusCode == HttpStatusCode.Forbidden) throw new MobileWalletForbiddenException();
        if (!response.IsSuccessStatusCode)
        {
            // A refusal the API words for people (a check that couldn't reach the provider) is shown as it is.
            if (method != HttpMethod.Get && await MessageOfAsync(response, token) is { } message) throw new MobileWalletRefusedException(message);
            throw new HttpRequestException($"The wallet answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<T>(token) ?? throw new HttpRequestException("The wallet answered with nothing.");
    }

    private static async Task<string?> MessageOfAsync(HttpResponseMessage response, CancellationToken token)
    {
        try { return (await response.Content.ReadFromJsonAsync<ApiError>(token))?.Message is { Length: > 0 } message ? message : null; }
        catch (Exception error) when (error is JsonException or NotSupportedException) { return null; }
    }

    private sealed record ApiError(string? Message);
}
