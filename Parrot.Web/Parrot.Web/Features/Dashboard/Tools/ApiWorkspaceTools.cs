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
/// never given access here. Signing in to a provider isn't built yet: the page only offers Connect for the tools the
/// API lists as connectable, and the sign-in steps fail with a message the connect window shows. Failures throw the
/// ApiException the screens already show the message of.
/// </summary>
public sealed class ApiWorkspaceTools(HttpClient http, AuthState auth) : IWorkspaceTools
{
    public const string NotYet = "Connecting this tool isn't available yet.";

    // The API names statuses ("Connected").
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public bool Available => true;

    public bool IsPreview => false;

    public bool SupportsAgentAccess => false;

    public async Task<WorkspaceToolsSnapshot> ReadAsync(CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Get, "api/tools");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        ToolsReply reply = await ReadAsync<ToolsReply>(response, ct);
        return new WorkspaceToolsSnapshot(reply.Connections ?? [], [], reply.CanManage, reply.Connectable ?? []);
    }

    public async Task DisconnectAsync(Guid connectionId, int expectedRevision, CancellationToken ct = default)
    {
        using HttpRequestMessage request = Authorized(HttpMethod.Delete, $"api/tools/connections/{connectionId}?expectedRevision={expectedRevision}");
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
    }

    public Task<ToolAgentAccess> SetAccessAsync(ToolAgentAccess access, CancellationToken ct = default) => throw NotBuilt();

    public Task<ToolSetup> BeginAsync(string toolId, Guid? connectionId = null, bool signInAgain = false, CancellationToken ct = default) => throw NotBuilt();

    public Task<ToolSetup> CheckAuthorizationAsync(Guid setupId, CancellationToken ct = default) => throw NotBuilt();

    public Task<ToolSetup> SubmitKeysAsync(Guid setupId, string publicKey, string secretKey, CancellationToken ct = default) => throw NotBuilt();

    public Task<SheetDetails> ReadSheetAsync(Guid setupId, string spreadsheetId, CancellationToken ct = default) => throw NotBuilt();

    public Task<ToolConnection> ConfigureAsync(Guid setupId, ConfigureToolRequest request, CancellationToken ct = default) => throw NotBuilt();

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

    private sealed record ToolsReply(IReadOnlyList<ToolConnection>? Connections, bool CanManage, IReadOnlyList<string>? Connectable);
}
