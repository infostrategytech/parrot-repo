using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Features.Dashboard.Paying;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.Catalog;

/// <summary>
/// The business's default payment rule, kept by the catalog service (/api/catalog/payment-rule) next to its items, so
/// the AI reads the same terms the business set. Called as the signed-in person with their session token.
/// </summary>
public sealed class ApiPayRules(HttpClient http, AuthState auth) : IPayRulesStore, IDisposable
{
    private const string Path = "api/catalog/payment-rule";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public void Dispose() => http.Dispose();

    public async Task<PayRule?> ReadAsync(CancellationToken cancellationToken = default)
        => (await SendAsync(HttpMethod.Get, null, cancellationToken)).Rule?.ToRule();

    public async Task<PayRule> SaveAsync(PayRule rule, CancellationToken cancellationToken = default)
    {
        PayRuleBody body = PayRuleBody.From(rule) ?? throw new ArgumentException("Only a finished payment rule can be saved.", nameof(rule));
        PayDefaultBody saved = await SendAsync(HttpMethod.Put, body, cancellationToken);
        return saved.Rule?.ToRule() ?? rule;
    }

    private async Task<PayDefaultBody> SendAsync(HttpMethod method, PayRuleBody? body, CancellationToken ct)
    {
        string token = auth.IsAuthenticated ? auth.CurrentUser!.Token : throw new InvalidOperationException("Sign in to continue.");
        using HttpRequestMessage request = new(method, Path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
        return await response.Content.ReadFromJsonAsync<PayDefaultBody>(Json, ct)
            ?? throw new HttpRequestException("The catalog returned an empty response.");
    }
}
