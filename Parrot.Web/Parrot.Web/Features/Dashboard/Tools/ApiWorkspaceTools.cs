using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Dashboard.Tools;

/// <summary>
/// The session's workspace's tools, kept by the API (api/tools). Tools are used by people for now, so agents are
/// never given access here. Only Google Calendar connects so far: the page offers Connect only for the tools the API
/// lists as connectable, and the steps other tools would need fail with a message the connect window shows.
/// Failures throw the ApiException the screens already show the message of.
/// </summary>
public sealed class ApiWorkspaceTools(HttpClient http, AuthState auth) : IWorkspaceTools
{
    public const string NotYet = "Connecting this tool isn't available yet.";

    // The API names statuses ("Connected").
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public bool Available => true;

    public bool IsPreview => false;

    public bool SupportsAgentAccess => true;

    public async Task<WorkspaceToolsSnapshot> ReadAsync(string? agentId = null, CancellationToken ct = default)
    {
        string path = agentId is { Length: > 0 } id ? $"api/tools?agentId={Uri.EscapeDataString(id)}" : "api/tools";
        using HttpRequestMessage request = Authorized(HttpMethod.Get, path);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        ToolsReply reply = await ReadAsync<ToolsReply>(response, ct);
        List<ToolConnection> connections = [.. (reply.Connections ?? []).Select(MapConnection)];

        List<ToolAgentAccess> agentAccess = [];
        if (reply.AgentAccess is { } accesses)
        {
            foreach (ApiAgentAccess access in accesses)
            {
                ToolActionMode mode = access.Mode == "AskFirst" ? ToolActionMode.AskFirst : ToolActionMode.Automatic;
                agentAccess.Add(new ToolAgentAccess(access.AgentId, access.ConnectionId, access.Actions, mode, 0));
            }
        }

        return new WorkspaceToolsSnapshot(connections, agentAccess, reply.CanManage, reply.Connectable ?? []);
    }

    private static ToolConnection MapConnection(ApiConnection api)
    {
        ToolSettings? settings = null;
        if (api.ToolId == "calendly" && api.SettingsJson is { } json)
        {
            try
            {
                ApiCalendlySettings? parsed = JsonSerializer.Deserialize<ApiCalendlySettings>(json, Json);
                if (parsed?.EventTypes is { } types)
                {
                    settings = new ToolSettings(Services: [.. types.Select(et =>
                        new ToolResource(et.Uri ?? "", et.Name ?? "", $"{et.DurationMinutes} min", Hidden: et.Hidden, Paid: et.Paid))]);
                }
            }
            catch (JsonException) { }
        }
        else if (api.ToolId == "cal-com" && api.SettingsJson is { } calComJson)
        {
            try
            {
                ApiCalComSettings? parsed = JsonSerializer.Deserialize<ApiCalComSettings>(calComJson, Json);
                if (parsed?.EventTypes is { } types)
                {
                    settings = new ToolSettings(Services: [.. types.Select(et =>
                        new ToolResource(et.Id ?? "", et.Name ?? "", $"{et.DurationMinutes} min", Hidden: et.Hidden))]);
                }
            }
            catch (JsonException) { }
        }
        return new ToolConnection(api.Id, api.ToolId, api.AccountName, null, settings, api.Granted, api.BooksInChat, api.Status, api.ConnectedAt, api.Revision, api.AllowDoubleBooking);
    }

    public async Task DisconnectAsync(Guid connectionId, int expectedRevision, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Delete, $"api/tools/connections/{connectionId}?expectedRevision={expectedRevision}");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
    }

    public async Task<ToolAgentAccess> SetAccessAsync(ToolAgentAccess access, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Put, $"api/tools/agents/{Uri.EscapeDataString(access.AgentId)}/{access.ConnectionId}");
        string mode = access.Mode == ToolActionMode.AskFirst ? "AskFirst" : "Automatic";
        request.Content = JsonContent.Create(new { actions = access.Actions, mode }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
        return access;
    }

    /// <summary>Google Calendar: the API answers with Google's sign-in address, or none when it's connected and only changing.</summary>
    public async Task<ToolSetup> BeginAsync(string toolId, Guid? connectionId = null, bool signInAgain = false, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Post, "api/tools/setups");
        request.Content = JsonContent.Create(new { toolId, connectionId, signInAgain }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync<ToolSetup>(response, ct);
    }

    /// <summary>After Google sends the person back: who signed in and what they allowed.</summary>
    public async Task<ToolSetup> CheckAuthorizationAsync(Guid setupId, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Get, $"api/tools/setups/{setupId}");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync<ToolSetup>(response, ct);
    }

    public async Task<ToolSignInResult> FinishSignInAsync(string? code, string? state, string? error, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Post, "api/tools/setups/complete");
        request.Content = JsonContent.Create(new { code, state, error }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync<ToolSignInResult>(response, ct);
    }

    public Task<ToolSetup> SubmitKeysAsync(Guid setupId, string publicKey, string secretKey, CancellationToken ct = default) => throw NotBuilt();

    public Task<SheetDetails> ReadSheetAsync(Guid setupId, string spreadsheetId, CancellationToken ct = default) => throw NotBuilt();

    /// <summary>Sends the revision and, for Calendly and Cal.com, the selected services' ids.</summary>
    public async Task<ToolConnection> ConfigureAsync(Guid setupId, ConfigureToolRequest request, CancellationToken ct = default)
    {
        using HttpRequestMessage message = Authorized(HttpMethod.Post, $"api/tools/setups/{setupId}/configure");
        string[]? selectedServiceUris = request.Settings?.Services is { } services ? [.. services.Select(s => s.Id)] : null;
        message.Content = selectedServiceUris is null
            ? JsonContent.Create(new { expectedRevision = request.ExpectedRevision }, options: Json)
            : JsonContent.Create(new { expectedRevision = request.ExpectedRevision, selectedServiceUris }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(message, ct);
        return MapConnection(await ReadAsync<ApiConnection>(response, ct));
    }

    public async Task<ToolConnection> UpdateGoogleCalendarSettingsAsync(Guid connectionId, bool allowDoubleBooking, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Put, $"api/tools/connections/{connectionId}/google-calendar/settings");
        request.Content = JsonContent.Create(new { allowDoubleBooking }, options: Json);
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return MapConnection(await ReadAsync<ApiConnection>(response, ct));
    }

    // A 4xx, so a window shows the words rather than "check your connection".
    private static ApiException NotBuilt() => new(HttpStatusCode.BadRequest, NotYet, null, []);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await response.EnsureApiSuccessAsync();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
            ?? throw new HttpRequestException("The server returned an empty response.");
    }

    private HttpRequestMessage Authorized(HttpMethod method, string path)
    {
        string token = auth.CurrentUser?.Token
            ?? throw new InvalidOperationException("Tools are only reachable while signed in.");
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private sealed record ToolsReply(IReadOnlyList<ApiConnection>? Connections, bool CanManage, IReadOnlyList<string>? Connectable,
        IReadOnlyList<ApiAgentAccess>? AgentAccess = null);

    private sealed record ApiAgentAccess(string AgentId, Guid ConnectionId, IReadOnlyList<string> Actions, string Mode);

    // Mirrors the api/tools connection response, including fields the web ToolConnection record doesn't have.
    private sealed record ApiConnection(
        Guid Id, string ToolId, string? AccountName, IReadOnlyList<string> Granted,
        ToolConnectionStatus Status, DateTimeOffset? ConnectedAt, int Revision,
        bool BooksInChat = false, string? SettingsJson = null, bool AllowDoubleBooking = false);

    // Minimal structure for deserialising the Calendly SettingsJson stored on the connection.
    private sealed record ApiCalendlySettings(IReadOnlyList<ApiCalendlyEventType>? EventTypes);
    private sealed record ApiCalendlyEventType(string? Uri, string? Name, int DurationMinutes, bool Hidden, bool Paid);

    // The same for Cal.com: its event types are known by Cal.com's id.
    private sealed record ApiCalComSettings(IReadOnlyList<ApiCalComEventType>? EventTypes);
    private sealed record ApiCalComEventType(string? Id, string? Name, int DurationMinutes, bool Hidden);
}
