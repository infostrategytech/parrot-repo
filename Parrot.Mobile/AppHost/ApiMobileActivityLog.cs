using Parrot.Web.Features.Settings;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Settings › Activity log on the phone: the business's log from the API (GET api/activity), read as the web reads it
/// and worded by the same sentences. The owner's alone, as on the web; there's no download on the phone.
/// </summary>
public sealed class ApiMobileActivityLog(MobileApiSession api) : IActivityLog
{
    public bool Available => api.Current is { } session && string.Equals(session.Role, "Owner", StringComparison.OrdinalIgnoreCase);

    public async Task<ActivityPage> ListAsync(ActivityQuery query, CancellationToken ct = default) =>
        ActivityApi.ToPage(await api.RequestAsync<ActivityApi.Page>(HttpMethod.Get, ActivityApi.Path(query, query.Offset, query.Limit), null, ct));

    public Task<string> ExportCsvAsync(ActivityQuery query, CancellationToken ct = default) => throw new NotSupportedException();
}
