using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Components.Pages.Dashboard.AiAgents;
using Parrot.Web.Features.Dashboard.AiAgents;

namespace Parrot.Mobile.AppHost;

/// <summary>Omni's paged Agents and channel assignments, using the same workspace session as the web.</summary>
public sealed partial class ApiMobileAgentDirectory(MobileApiSession api, HttpClient omni) : IMobileAgentDirectory, IMobileAgentManagement
{
    private static readonly Uri Address = new("https://api.omni.irechargetech.com/");
    private static readonly HttpClient LiveClient = new(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = Address };
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly HashSet<string> Platforms = new(StringComparer.OrdinalIgnoreCase) { "whatsapp", "instagram", "facebook", "tiktok" };

    // Don't send a test server's sign-in session to the production AI service.
    public ApiMobileAgentDirectory(MobileApiSession api) : this(api, LiveClient) { }
    public bool Available => MobileBackend.Address == new Uri(MobileBackend.DefaultUrl);

    private async Task<List<ChannelRow>?> ReadChannelsAsync(MobileApiSessionData session, CancellationToken token)
    {
        try { return await ReadPagesAsync<ChannelRow>("api/v1/channels", session, token); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException) { return null; }
    }

    // The same person and workspace, across sign-in renewals.
    private static bool SameAccount(MobileApiSessionData? one, MobileApiSessionData? other) => one is not null && other is not null && one.Account == other.Account;

    public async Task<MobileAgentDirectoryResult> ReadAsync(CancellationToken cancellationToken)
    {
        var session = api.Current;
        if (!Available) return new(MobileAgentDirectoryStatus.Unavailable, []);
        if (session is null || string.IsNullOrWhiteSpace(session.Token) || string.IsNullOrWhiteSpace(session.CurrentWorkspaceId))
            return new(MobileAgentDirectoryStatus.SignInRequired, []);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        // Where each agent answers, read alongside the agents rather than after them (designer, 7 December 2026).
        var channelsRead = ReadChannelsAsync(session, timeout.Token);
        List<AgentRow> rows;
        try
        {
            rows = await ReadPagesAsync<AgentRow>("api/v1/agents", session, timeout.Token);
            if (rows.Any(row => string.IsNullOrWhiteSpace(row.AgentId) || string.IsNullOrWhiteSpace(row.Name) ||
                    row.Status is not ("draft" or "published") || row.IsLive is null || (row.IsLive is true && row.Status == "draft")) ||
                rows.Select(row => row.AgentId).Distinct(StringComparer.Ordinal).Count() != rows.Count)
                return new(MobileAgentDirectoryStatus.Unavailable, []);
        }
        catch (HttpRequestException ex)
        {
            EnsureSameSession(session, cancellationToken);
            return new(ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized => MobileAgentDirectoryStatus.SignInRequired,
                HttpStatusCode.Forbidden => MobileAgentDirectoryStatus.Forbidden,
                _ => MobileAgentDirectoryStatus.Unavailable,
            }, []);
        }
        catch (Exception ex) when (ex is JsonException or OperationCanceledException)
        {
            EnsureSameSession(session, cancellationToken);
            return new(MobileAgentDirectoryStatus.Unavailable, []);
        }
        if (rows.Count == 0) return new(MobileAgentDirectoryStatus.Loaded, [], ChannelsLoaded: true);

        List<ChannelRow>? assignments = null;
        // A slow or dropped read is tried once more before the page says it couldn't check (it said so on a first open).
        var channels = await channelsRead;
        if (channels is null && SameAccount(api.Current, session)) channels = await ReadChannelsAsync(session, timeout.Token);
        EnsureSameSession(session, cancellationToken);
        // With an incomplete assignment list, keep the directory but don't guess any channel state.
        if (channels is not null && channels.All(row => !string.IsNullOrWhiteSpace(row.AgentId) && row.Enabled is not null &&
                (row.Enabled is false || (row.Platform is not null && Platforms.Contains(row.Platform)))))
            assignments = channels;
        EnsureSameSession(session, cancellationToken);
        var enabled = (assignments ?? []).Where(link => link.Enabled is true).ToLookup(link => link.AgentId, StringComparer.Ordinal);
        var paired = rows.OrderBy(row => row.CreatedAt).Select(row =>
            (Row: row, Model: ToAgent(row, enabled[row.AgentId].Select(link => link.Platform!)))).ToList();
        if (SameAccount(_workspace, session))
        {
            _remembered.Clear();
            foreach (var (row, model) in paired)
                _remembered[row.AgentId!] = new(row, ToAgent(row, enabled[row.AgentId].Select(link => link.Platform!)), model);
        }
        return new(MobileAgentDirectoryStatus.Loaded, paired.Select(item => item.Model).ToList(), assignments is not null);
    }

    private async Task<List<T>> ReadPagesAsync<T>(string path, MobileApiSessionData session, CancellationToken cancellationToken) where T : class
    {
        var all = new List<T>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            EnsureSameSession(session, cancellationToken);
            var target = cursor is null ? path : $"{path}?cursor={Uri.EscapeDataString(cursor)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
            // Omni authorization failure is not proof the main yára session has expired.
            using var response = await omni.SafeSendAsync(request, cancellationToken);
            EnsureSameSession(session, cancellationToken);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<Page<T>>(Json, cancellationToken);
            EnsureSameSession(session, cancellationToken);
            if (page?.Items is not { } items || items.Any(item => item is null))
                throw new JsonException("Omni did not return an items list.");
            all.AddRange(items);
            cursor = page.NextCursor;
            if (cursor is not null && (string.IsNullOrWhiteSpace(cursor) || !seen.Add(cursor)))
                throw new JsonException("Omni returned an invalid page cursor.");
        } while (cursor is not null);
        return all;
    }

    private void EnsureSameSession(MobileApiSessionData session, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SameAccount(session, api.Current)) throw new OperationCanceledException("The workspace changed.");
    }

    private sealed record Page<T>(List<T>? Items, string? NextCursor);
    private sealed record AgentRow(string? AgentId, string? Name, string? Description, string? Avatar, string? Status, bool? IsLive, string? UseCase, string? Role,
        string? Brief, string? Industry, string? Website, bool? HumanTakeover, JsonElement? Settings, int? Version, DateTimeOffset? CreatedAt,
        string? JobSummary = null);
    private sealed record ChannelRow(string? AgentId, string? Platform, bool? Enabled, Guid? ConnectionId, int? Version);
}
