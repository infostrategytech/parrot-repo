using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Parrot.Mobile.AppHost;

/// <summary>Creates a separate workspace using the existing web API. Opening it is a distinct operation.</summary>
public sealed class ApiMobileWorkspaceCreation(MobileApiSession api) : IMobileWorkspaceCreation
{
    public bool Available => api.Current is { NeedsWorkspaceSetup: false };

    public async Task<MobileWorkspaceCreationResult> CreateWorkspaceAsync(string name, ReadOnlyMemory<byte>? logo, string? logoContentType, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        name = name.Trim();
        if (name.Length is < 1 or > 80) return new(null, MobileWorkspaceCreationProblem.NameRequired);
        if (api.Current is not { NeedsWorkspaceSetup: false } session)
            return new(null, MobileWorkspaceCreationProblem.Rejected);

        string? logoUrl = null;
        if (logo is { } image)
        {
            var extension = logoContentType switch { "image/jpeg" => "jpg", "image/png" => "png", "image/webp" => "webp", _ => null };
            if (extension is null || image.Length is < 1 or > 2 * 1024 * 1024)
                return new(null, MobileWorkspaceCreationProblem.LogoNotSaved);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var upload = new MultipartFormDataContent();
                var file = new ByteArrayContent(image.ToArray());
                file.Headers.ContentType = new MediaTypeHeaderValue(logoContentType!);
                upload.Add(file, "file", $"business-logo.{extension}");
                using var request = api.Authorized(HttpMethod.Post, "api/user/image");
                if (!ReferenceEquals(api.Current, session)) return new(null, MobileWorkspaceCreationProblem.Rejected);
                request.Content = upload;
                using var response = await api.SendAsync(request, timeout.Token);
                if (!response.IsSuccessStatusCode) return new(null, MobileWorkspaceCreationProblem.LogoNotSaved);
                var uploaded = await response.Content.ReadFromJsonAsync<ImageUpload>(timeout.Token);
                if (!Uri.TryCreate(uploaded?.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                    return new(null, MobileWorkspaceCreationProblem.LogoNotSaved);
                logoUrl = uploaded!.Url;
            }
            catch (Exception error) when (error is HttpRequestException or JsonException or UnauthorizedAccessException ||
                error is OperationCanceledException && !token.IsCancellationRequested)
            { return new(null, MobileWorkspaceCreationProblem.LogoNotSaved); }
        }

        token.ThrowIfCancellationRequested();
        using var createTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        createTimeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            using var request = api.Authorized(HttpMethod.Post, "api/workspaces");
            if (!ReferenceEquals(api.Current, session)) return new(null, MobileWorkspaceCreationProblem.Rejected);
            request.Content = JsonContent.Create(new NewWorkspace(name, logoUrl));
            using var response = await api.SendAsync(request, createTimeout.Token);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or
                HttpStatusCode.Conflict or HttpStatusCode.TooManyRequests)
                return new(null, MobileWorkspaceCreationProblem.Rejected);
            if (response.StatusCode != HttpStatusCode.Created)
                return new(null, MobileWorkspaceCreationProblem.Unconfirmed);
            var created = await response.Content.ReadFromJsonAsync<CreatedWorkspace>(createTimeout.Token);
            // A malformed success may still have created a workspace; never turn it into a blind retry.
            if (!ReferenceEquals(api.Current, session) || string.IsNullOrWhiteSpace(created?.Id) ||
                created.Id == session.CurrentWorkspaceId || !string.Equals(created.OwnerId, session.UserId, StringComparison.Ordinal))
                return new(null, MobileWorkspaceCreationProblem.Unconfirmed);
            return new(created.Id);
        }
        catch (UnauthorizedAccessException) { return new(null, MobileWorkspaceCreationProblem.Rejected); }
        catch (Exception error) when (error is HttpRequestException or JsonException || error is OperationCanceledException && !token.IsCancellationRequested)
        { return new(null, MobileWorkspaceCreationProblem.Unconfirmed); }
    }

    private sealed record NewWorkspace(string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LogoUrl);
    private sealed record ImageUpload(string? Url);
    private sealed record CreatedWorkspace(string? Id, string? OwnerId);
}
