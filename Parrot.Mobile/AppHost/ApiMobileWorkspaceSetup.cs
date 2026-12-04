using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Parrot.Mobile.AppHost;

/// <summary>Names the workspace already made at sign-in, using the same update and optional image upload as web.</summary>
public sealed class ApiMobileWorkspaceSetup(MobileApiSession api, MobileAuthSession auth) : IMobileWorkspaceSetup
{
    public bool Available => true;
    private sealed record ImageUpload(string? Url);
    private sealed record Workspace(string Id, string? Name, string? LogoUrl);

    public async Task<MobileWorkspaceSetupProblem> CreateAsync(string businessName, ReadOnlyMemory<byte>? logo, string? logoContentType, CancellationToken token)
    {
        var name = businessName.Trim();
        if (name.Length == 0) return MobileWorkspaceSetupProblem.NameRequired;
        if (name.Length > 80) return MobileWorkspaceSetupProblem.Unexpected;
        if (api.Current is not { NeedsWorkspaceSetup: true } session || !auth.SignedIn) return MobileWorkspaceSetupProblem.Unavailable;
        try
        {
            string? logoUrl = null;
            if (logo is { } image)
            {
                var extension = logoContentType?.ToLowerInvariant() switch
                {
                    "image/jpeg" => "jpg", "image/png" => "png", "image/webp" => "webp", _ => null,
                };
                if (extension is null || image.Length == 0 || image.Length > 2 * 1024 * 1024) return MobileWorkspaceSetupProblem.LogoNotSaved;
                using var file = new ByteArrayContent(image.ToArray());
                file.Headers.ContentType = new MediaTypeHeaderValue(logoContentType!);
                using var upload = new MultipartFormDataContent { { file, "file", $"business-logo.{extension}" } };
                try
                {
                    using var response = await api.SendCheckedAsync(HttpMethod.Post, "api/user/image", upload, token);
                    logoUrl = (await response.Content.ReadFromJsonAsync<ImageUpload>(token))?.Url;
                    if (string.IsNullOrWhiteSpace(logoUrl)) return MobileWorkspaceSetupProblem.LogoNotSaved;
                }
                catch (HttpRequestException error) when (error.StatusCode is not null and not HttpStatusCode.Unauthorized)
                { return MobileWorkspaceSetupProblem.LogoNotSaved; }
            }

            if (!ReferenceEquals(api.Current, session) || !auth.SignedIn) return MobileWorkspaceSetupProblem.Unavailable;
            var updated = await api.RequestAsync<Workspace>(HttpMethod.Put, $"api/workspaces/{Uri.EscapeDataString(session.WorkspaceId)}",
                new { name, logoUrl }, token);
            if (!string.Equals(updated.Id, session.WorkspaceId, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(updated.Name))
                return MobileWorkspaceSetupProblem.Unexpected;
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(api.Current, session) || !auth.SignedIn) return MobileWorkspaceSetupProblem.Unavailable;
            session.BusinessName = updated.Name;
            session.LogoUrl = updated.LogoUrl;
            await api.KeepAsync(session);
            auth.CompleteWorkspaceSetup();
            return MobileWorkspaceSetupProblem.None;
        }
        catch (HttpRequestException error) when (error.StatusCode is null) { return MobileWorkspaceSetupProblem.Offline; }
        catch (HttpRequestException) { return MobileWorkspaceSetupProblem.Unexpected; }
        catch (TaskCanceledException) when (!token.IsCancellationRequested) { return MobileWorkspaceSetupProblem.Offline; }
        catch (JsonException) { return MobileWorkspaceSetupProblem.Unexpected; }
        catch (UnauthorizedAccessException) { return MobileWorkspaceSetupProblem.Unavailable; }
    }
}
