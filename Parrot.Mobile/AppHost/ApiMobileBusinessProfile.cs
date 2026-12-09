using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Parrot.Web.Features.Settings;

namespace Parrot.Mobile.AppHost;

/// <summary>Reads the active workspace; owners can change its name and logo using the web's existing API.</summary>
public sealed class ApiMobileBusinessProfile(MobileApiSession api) : IMobileBusinessProfile
{
    private const string WorkspacePath = "api/workspaces";
    private const int LogoLimit = 2 * 1024 * 1024;
    private (MobileApiSessionData Session, MobileBusiness Business)? _viewed;

    public bool Available => true;
    public bool DetailsAvailable => false;
    public event Action<MobileBusiness>? Saved;

    public async Task<MobileBusiness> ReadAsync(CancellationToken cancellationToken)
    {
        var session = api.Current ?? throw new UnauthorizedAccessException("Sign in first.");
        _viewed = null;
        var rows = await RequestAsync<List<WorkspaceRow>>(session, HttpMethod.Get, WorkspacePath, null, cancellationToken);
        var row = rows.Find(item => string.Equals(item.Id, session.CurrentWorkspaceId, StringComparison.Ordinal))
            ?? throw new HttpRequestException("The active workspace wasn’t found.", null, HttpStatusCode.NotFound);
        var business = ToBusiness(row, session);
        _viewed = (session, business);
        return business;
    }

    public Task<MobileBusiness> SaveAsync(MobileBusiness business, CancellationToken cancellationToken)
    {
        var (session, current) = RequireOwner(business.WorkspaceId, cancellationToken);
        var name = business.Name.Trim();
        if (name.Length is < 1 or > 256) throw new InvalidOperationException("Enter a valid business name.");
        // This action only writes the name. It cannot overwrite a logo or unsupported details.
        return name == current.Name ? Task.FromResult(current)
            : UpdateAsync(session, current.WorkspaceId!, JsonContent.Create(new { name }), cancellationToken);
    }

    public async Task<MobileBusiness> SetLogoAsync(string workspaceId, byte[]? bytes, string? contentType, CancellationToken cancellationToken)
    {
        var (session, _) = RequireOwner(workspaceId, cancellationToken);
        // Empty, not null, asks the existing workspace API to remove the logo.
        var logoUrl = "";
        if (bytes is not null)
        {
            var extension = contentType switch { "image/png" => "png", "image/jpeg" => "jpg", "image/webp" => "webp", _ => null };
            if (bytes.Length is < 1 or > LogoLimit || extension is null)
                throw new InvalidDataException("Choose a PNG, JPG or WebP image that’s 2 MB or smaller.");
            using var upload = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(contentType!);
            upload.Add(file, "file", $"business-logo.{extension}");
            var uploaded = await RequestAsync<ImageUpload>(session, HttpMethod.Post, "api/user/image", upload, cancellationToken);
            if (!IsWebUrl(uploaded.Url)) throw new HttpRequestException("The upload didn’t return a usable logo.");
            logoUrl = uploaded.Url!;
        }

        // Check again after the picker/upload. Never attach a file to a different workspace.
        RequireOwner(workspaceId, cancellationToken);
        return await UpdateAsync(session, workspaceId, JsonContent.Create(new { logoUrl }), cancellationToken);
    }

    private (MobileApiSessionData Session, MobileBusiness Business) RequireOwner(string? workspaceId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_viewed is not { } state || !ReferenceEquals(api.Current, state.Session) ||
            !string.Equals(workspaceId, state.Business.WorkspaceId, StringComparison.Ordinal) ||
            !string.Equals(workspaceId, state.Session.CurrentWorkspaceId, StringComparison.Ordinal))
            throw new InvalidOperationException("Open this workspace’s business profile again before making changes.");
        if (!state.Business.CanEdit) throw new UnauthorizedAccessException("Only the workspace owner can edit these details.");
        return state;
    }

    private async Task<MobileBusiness> UpdateAsync(MobileApiSessionData session, string workspaceId, HttpContent content, CancellationToken token)
    {
        var row = await RequestAsync<WorkspaceRow>(session, HttpMethod.Put, $"{WorkspacePath}/{Uri.EscapeDataString(workspaceId)}", content, token);
        if (!string.Equals(row.Id, workspaceId, StringComparison.Ordinal) || !string.Equals(row.OwnerId, session.UserId, StringComparison.Ordinal))
            throw new HttpRequestException("The workspace update couldn’t be confirmed.");

        EnsureSameSession(session, token);
        var business = ToBusiness(row, session);
        _viewed = (session, business);
        session.BusinessName = row.Name;
        session.LogoUrl = business.LogoUrl;
        Saved?.Invoke(business);
        return business;
    }

    private async Task<T> RequestAsync<T>(MobileApiSessionData session, HttpMethod method, string path, HttpContent? content, CancellationToken token)
    {
        using var body = content;
        EnsureSameSession(session, token);
        using var request = api.Authorized(method, path);
        request.Content = content;
        EnsureSameSession(session, token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await api.SendAsync(request, timeout.Token);
            EnsureSameSession(session, token);
            response.EnsureSuccessStatusCode();
            var value = await response.Content.ReadFromJsonAsync<T>(timeout.Token)
                ?? throw new HttpRequestException("The server returned no workspace details.");
            EnsureSameSession(session, token);
            return value;
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested && ReferenceEquals(api.Current, session))
        { throw new HttpRequestException("The server didn’t answer in time.", ex); }
        catch (JsonException ex) { throw new HttpRequestException("Couldn’t read the workspace details.", ex); }
    }

    private void EnsureSameSession(MobileApiSessionData session, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(api.Current, session))
            throw new OperationCanceledException("The active workspace changed.");
    }

    private static MobileBusiness ToBusiness(WorkspaceRow row, MobileApiSessionData session) =>
        new(row.Name ?? "", IsWebUrl(row.LogoUrl) ? row.LogoUrl : null, null, BusinessDetails.Defaults, row.Id,
            CanEdit: string.Equals(row.OwnerId, session.UserId, StringComparison.Ordinal));

    private static bool IsWebUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http";

    private sealed record WorkspaceRow(string Id, string? Name, string? LogoUrl, string? OwnerId);
    private sealed record ImageUpload(string? Url);
}
