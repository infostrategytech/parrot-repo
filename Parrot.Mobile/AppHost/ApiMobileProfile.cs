using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Mobile.AppHost;

/// <summary>Account details and the next sign-in destination, using the web's APIs.</summary>
public sealed class ApiMobileProfile(MobileApiSession api) : IMobileProfile, IMobileWorkspacePreference
{
    private const string ProfilePath = "api/user/profile";
    private const string WorkspacesPath = "api/workspaces";
    private MobileApiSessionData? _profileSession;
    private (MobileApiSessionData Session, MobileWorkspacePreference Preference)? _workspaceOptions;

    public event Action<MobileProfile>? Saved;
    public bool Available => true;

    public async Task<MobileProfile?> ReadAsync(CancellationToken token = default)
    {
        var session = CurrentSession();
        using var response = await SendAsync(session, HttpMethod.Get, ProfilePath, null, token);
        var profile = await ReadProfileAsync(response, session, token);
        _profileSession = session;
        return profile;
    }

    public async Task<MobileProfile> SaveAsync(MobileProfileUpdate changes, CancellationToken token = default)
    {
        var session = CurrentSession();
        if (!ReferenceEquals(_profileSession, session))
            throw new InvalidOperationException("Reload your profile before saving.");

        if (changes.FirstName is null && changes.LastName is null && changes.Phone is null)
            throw new InvalidOperationException("There are no profile changes to save.");

        var phone = changes.Phone;
        if (phone is not null && (phone.CountryCode.Length is < 1 or > 3 || phone.CountryCode[0] == '0' || phone.Number.Length < 6 ||
            phone.CountryCode.Length + phone.Number.Length > 15 ||
            !phone.CountryCode.All(char.IsAsciiDigit) || !phone.Number.All(char.IsAsciiDigit)))
            throw new MobileProfilePhoneException();

        // Send the explicit international form as well as the chosen code. A national
        // number can start with those same digits; the server otherwise strips them.
        using var response = await SendAsync(session, HttpMethod.Put, ProfilePath,
            JsonContent.Create(new ProfileUpdate(changes.FirstName, changes.LastName, phone?.CountryCode, phone?.Display)), token);
        if (phone is not null && response.StatusCode == HttpStatusCode.Conflict) throw new MobilePhoneInUseException();
        if (phone is not null && response.StatusCode == HttpStatusCode.BadRequest)
        {
            // The existing API's phone validation comes back as part of its normal validation error body.
            var message = await MobileApiSession.ProblemAsync(response, token);
            if (message.Contains("phone", StringComparison.OrdinalIgnoreCase) || message.Contains("dial code", StringComparison.OrdinalIgnoreCase))
                throw new MobileProfilePhoneException();
        }

        var profile = await ReadProfileAsync(response, session, token);
        Saved?.Invoke(profile);
        return profile;
    }

    public Task<MobileProfile> SetPhotoAsync(byte[]? bytes, string? contentType, CancellationToken token) =>
        throw new NotSupportedException("Personal photos are not available on this account.");

    public async Task<MobileWorkspacePreference> ReadPreferenceAsync(CancellationToken token)
    {
        var session = CurrentSession();
        using var response = await SendAsync(session, HttpMethod.Get, WorkspacesPath, null, token);
        var rows = await ReadAsync<List<WorkspaceRow>>(response, token);
        EnsureSameSession(session, token);
        var valid = rows.Where(x => !string.IsNullOrWhiteSpace(x.Id)).DistinctBy(x => x.Id).ToList();
        var result = new MobileWorkspacePreference(
            valid.Select(w => new MobileWorkspace(w.Id, !string.IsNullOrWhiteSpace(w.Name) ? w.Name
                : !string.IsNullOrWhiteSpace(w.TeamName) ? w.TeamName : "Your workspace")).ToList(),
            valid.FirstOrDefault(w => w.IsDefault)?.Id);
        _workspaceOptions = (session, result);
        return result;
    }

    public async Task<MobileWorkspacePreference> SetPreferenceAsync(string? workspaceId, CancellationToken token)
    {
        var session = CurrentSession();
        if (_workspaceOptions is not { } options || !ReferenceEquals(options.Session, session) ||
            (workspaceId is not null && !options.Preference.Workspaces.Any(w => w.Id == workspaceId)))
            throw new InvalidOperationException("Choose a workspace from your current list.");

        // Null is explicit: it means resume. This changes the next sign-in, not the current workspace.
        using var response = await SendAsync(session, HttpMethod.Put, WorkspacesPath + "/default",
            JsonContent.Create(new { workspaceId }), token);
        if (response.StatusCode != HttpStatusCode.NoContent)
        {
            response.EnsureSuccessStatusCode();
            throw new HttpRequestException("The server did not confirm the starting workspace.");
        }
        var result = options.Preference with { DefaultWorkspaceId = workspaceId };
        _workspaceOptions = (session, result);
        return result;
    }

    private async Task<MobileProfile> ReadProfileAsync(HttpResponseMessage response, MobileApiSessionData session, CancellationToken token)
    {
        var profile = await ReadAsync<ProfileRow>(response, token);
        EnsureSameSession(session, token);
        if (!string.Equals(profile.UserId, session.UserId, StringComparison.Ordinal))
            throw new HttpRequestException("The profile did not match the signed-in account.");

        // The API's LogoUrl is the workspace logo, not the person's photo.
        return new(profile.FirstName ?? "", profile.LastName ?? "", profile.PhoneNumber ?? "", Email: profile.Email ?? session.Email);
    }

    private async Task<HttpResponseMessage> SendAsync(MobileApiSessionData session, HttpMethod method, string path, HttpContent? content, CancellationToken token)
    {
        using var payload = content;
        EnsureSameSession(session, token);
        using var request = api.Authorized(method, path);
        request.Content = content;
        EnsureSameSession(session, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        HttpResponseMessage response;
        try { response = await api.SendAsync(request, timeout.Token); }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested && ReferenceEquals(api.Current, session))
        { throw new HttpRequestException("The server did not answer in time.", error); }
        try { EnsureSameSession(session, token); return response; }
        catch { response.Dispose(); throw; }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(token)
                ?? throw new HttpRequestException("The server returned an empty response.");
        }
        catch (JsonException error) { throw new HttpRequestException("The server response couldn’t be read.", error); }
    }

    private MobileApiSessionData CurrentSession() => api.Current ?? throw new UnauthorizedAccessException("Sign in first.");

    private void EnsureSameSession(MobileApiSessionData session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, session)) throw new OperationCanceledException("The signed-in session changed.");
    }

    private sealed record ProfileRow(string UserId, string? Email, string? FirstName, string? LastName, string? PhoneNumber);
    private sealed record WorkspaceRow(string Id, string? Name, string? TeamName, bool IsDefault);
    private sealed record ProfileUpdate(
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FirstName,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LastName,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CountryCode,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Number);
}
