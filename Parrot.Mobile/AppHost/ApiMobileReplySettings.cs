using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// The workspace's reply settings on the AI service (<see cref="ReplySettingsWire"/>), on the phone's sign-in, as the
/// web's OmniReplySettings: the service reads the workspace from the token. Only against the production backend, as
/// the agents and the business knowledge.
/// </summary>
public sealed class ApiMobileReplySettings(MobileApiSession api, HttpClient omni) : IMobileReplySettings
{
    private static readonly HttpClient Calls = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://api.omni.irechargetech.com/"), Timeout = TimeSpan.FromSeconds(20),
    };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public ApiMobileReplySettings(MobileApiSession api) : this(api, Calls) { }

    public bool Available => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl);

    public async Task<WorkspaceReplySettings> GetAsync(CancellationToken cancellationToken = default) =>
        ReplySettingsWire.ToSettings(await SendAsync(HttpMethod.Get, null, null, cancellationToken));

    public async Task<WorkspaceReplySettings> UpdateAsync(WorkspaceReplySettings saved, ReplyVoice changed, CancellationToken cancellationToken = default)
    {
        if (ReplySettingsWire.FindProblem(changed) is { } problem) throw new ReplySettingsRefusedException(problem, readAgain: false);
        Dictionary<string, object> changes = ReplySettingsWire.Changes(saved.Voice, changed);
        if (changes.Count == 0) return saved;
        return ReplySettingsWire.ToSettings(await SendAsync(HttpMethod.Patch, changes, saved.Version, cancellationToken));
    }

    private async Task<ReplySettingsWire.Body> SendAsync(HttpMethod method, object? body, int? version, CancellationToken cancellationToken)
    {
        if (api.Current is { CanRenew: true } now && now.Expiry - DateTimeOffset.UtcNow <= MobileApiSession.RenewAhead) await api.RenewAsync(cancellationToken);
        MobileApiSessionData session = api.Current ?? throw new HttpRequestException("You're signed out. Sign in again.");
        using HttpRequestMessage request = new(method, ReplySettingsWire.Route);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: Json);
        if (version is { } value) request.Headers.TryAddWithoutValidation("If-Match", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using HttpResponseMessage response = await omni.SafeSendAsync(request, cancellationToken);
        if (!ReferenceEquals(session, api.Current) && api.Current?.Account != session.Account) throw new OperationCanceledException("The workspace changed.");
        if (!response.IsSuccessStatusCode)
        {
            if (ReplySettingsWire.RefusalFor(response.StatusCode, await MessageOfAsync(response, cancellationToken)) is { } refusal)
                throw new ReplySettingsRefusedException(refusal.Message, refusal.ReadAgain);
            throw new HttpRequestException($"The AI service answered {(int)response.StatusCode}.", null, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<ReplySettingsWire.Body>(Json, cancellationToken)
            ?? throw new JsonException("The AI service sent no settings back.");
    }

    // The service's { message } (or FastAPI's { detail }), for a value it refused (422).
    private static async Task<string?> MessageOfAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            JsonElement root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("detail", out JsonElement detail))
            {
                if (detail.ValueKind == JsonValueKind.String) return detail.GetString();
                root = detail;
            }
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out JsonElement message) && message.ValueKind == JsonValueKind.String
                ? message.GetString() : null;
        }
        catch (JsonException) { return null; }
    }
}
