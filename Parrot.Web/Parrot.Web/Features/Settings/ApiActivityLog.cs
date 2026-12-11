using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Parrot.Web.Features.Auth.State;
using Parrot.Web.Services;

namespace Parrot.Web.Features.Settings;

/// <summary>
/// The business's activity log from the API (GET api/activity), as the owner reads it in Settings › Activity log.
/// The download is built here from every page the filters match, in the same words the page shows.
/// </summary>
public sealed class ApiActivityLog(HttpClient http, AuthState auth) : IActivityLog
{
    private const int ExportPageSize = 200;

    public bool Available => true;

    public async Task<ActivityPage> ListAsync(ActivityQuery query, CancellationToken ct = default)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, ActivityApi.Path(query, query.Offset, query.Limit));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",
            auth.CurrentUser?.Token ?? throw new InvalidOperationException("The activity log is only reachable while signed in."));
        using HttpResponseMessage response = await http.SendAsync(request, ct);
        await response.EnsureApiSuccessAsync();
        ActivityApi.Page page = await response.Content.ReadFromJsonAsync<ActivityApi.Page>(ct) ?? throw new HttpRequestException("The server returned an empty response.");
        return ActivityApi.ToPage(page);
    }

    public async Task<string> ExportCsvAsync(ActivityQuery query, CancellationToken ct = default)
    {
        StringBuilder csv = new();
        csv.AppendLine("Date and time (UTC),Who,Role,What happened,Area,Made from,Device,What changed");
        for (int offset = 0; ; offset += ExportPageSize)
        {
            ActivityPage page = await ListAsync(query with { Offset = offset, Limit = ExportPageSize }, ct);
            foreach (ActivityEvent e in page.Items)
            {
                string changes = string.Join("; ", (e.Changes ?? []).Select(c => $"{c.Field}: {c.From ?? "None"} → {c.To ?? "None"}"));
                csv.AppendLine(string.Join(",",
                    Cell(e.OccurredAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
                    Cell(e.Actor.Name),
                    Cell(e.Actor.Detail),
                    Cell(ActivityWords.Sentence(e)),
                    Cell(ActivityWords.AreaName(ActivityWords.AreaOf(e.Action))),
                    Cell(ActivityWords.ClientName(e.Client)),
                    Cell(e.Device),
                    Cell(changes)));
            }

            if (page.Items.Count < ExportPageSize || offset + ExportPageSize >= page.Total)
            {
                return csv.ToString();
            }
        }
    }

    // Quoted when it has to be; a leading = + - @ is defused, so a spreadsheet never runs a name as a formula.
    private static string Cell(string? value)
    {
        string text = value ?? string.Empty;
        if (text.Length > 0 && "=+-@".Contains(text[0])) text = "'" + text;
        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }
}
