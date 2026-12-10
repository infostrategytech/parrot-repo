using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using Moq;
using Parrot.Api.Controllers;
using Parrot.Api.Middleware;
using Parrot.Api.Security;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Services.Auth;

/// <summary>
/// Signing devices out over HTTP, as the web and the phone do: the real AuthController and SessionActiveFilter, with
/// signed tokens naming their session. A signed-out device's token is refused at once, before it expires.
/// </summary>
public sealed class SessionEndpointsTests : IAsyncLifetime
{
    private const string Secret = "a-secret-long-enough-for-hmac-sha256-signing!!";
    private readonly FakeAuthSessionRepository _repository = new();
    private AuthSessions _sessions = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.MapInboundClaims = false;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)),
            };
        });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(_ => _sessions);
        builder.Services.AddSingleton(Mock.Of<IAuthService>());
        // Signing devices out is logged for the activity log.
        builder.Services.AddSingleton<global::Parrot.Application.Audit.IAuditTrail>(new Test.Parrot.Api.Tests.Audit.RecordingAuditTrail());
        builder.Services.AddScoped<global::Parrot.Application.Logging.IRequestContext, global::Parrot.Application.Logging.RequestContext>();
        builder.Services.AddControllers(options => options.Filters.Add<SessionActiveFilter>())
            .AddApplicationPart(typeof(AuthController).Assembly);
        _sessions = AuthSessionFixture.Sessions(_repository);

        _app = builder.Build();
        _app.UseMiddleware<GlobalExceptionMiddleware>();
        _app.UseAuthentication();
        _app.UseAuthorization();
        _app.MapControllers();
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    private static string Token(string user, Guid session) => new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
        claims: [new Claim("sub", user), new Claim(AuthService.SessionClaim, session.ToString())],
        expires: DateTime.UtcNow.AddMinutes(15),
        signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Secret)), SecurityAlgorithms.HmacSha256)));

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string token)
    {
        HttpRequestMessage request = new(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return _http.SendAsync(request);
    }

    [Fact]
    public async Task Signing_out_stops_this_devices_token_at_once_and_leaves_the_others()
    {
        (AuthSession phone, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession laptop, _) = await _sessions.StartAsync("user-1", "ws-1");
        string phoneToken = Token("user-1", phone.Id), laptopToken = Token("user-1", laptop.Id);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "api/auth/sessions", phoneToken)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Post, "api/auth/logout", phoneToken)).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "api/auth/sessions", phoneToken)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "api/auth/sessions", laptopToken)).StatusCode);
    }

    [Fact]
    public async Task The_list_marks_this_device_and_another_can_be_signed_out_from_here()
    {
        (AuthSession phone, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession laptop, _) = await _sessions.StartAsync("user-1", "ws-1");
        string phoneToken = Token("user-1", phone.Id);

        using JsonDocument list = JsonDocument.Parse(await (await SendAsync(HttpMethod.Get, "api/auth/sessions", phoneToken)).Content.ReadAsStringAsync());
        Assert.Equal(2, list.RootElement.GetArrayLength());
        JsonElement current = Assert.Single(list.RootElement.EnumerateArray(), s => s.GetProperty("current").GetBoolean());
        Assert.Equal(phone.Id, current.GetProperty("id").GetGuid());
        Assert.Equal(("web", "Chrome on macOS"), (current.GetProperty("client").GetString(), current.GetProperty("deviceName").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"api/auth/sessions/{laptop.Id}", phoneToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "api/auth/sessions", Token("user-1", laptop.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, $"api/auth/sessions/{laptop.Id}", phoneToken)).StatusCode);
    }

    [Fact]
    public async Task Someone_elses_device_cant_be_signed_out()
    {
        (AuthSession mine, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession theirs, _) = await _sessions.StartAsync("user-2", "ws-2");

        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, $"api/auth/sessions/{theirs.Id}", Token("user-1", mine.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "api/auth/sessions", Token("user-2", theirs.Id))).StatusCode);
    }

    [Fact]
    public async Task Signing_out_everywhere_else_keeps_this_device()
    {
        (AuthSession here, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession other1, _) = await _sessions.StartAsync("user-1", "ws-1");
        (AuthSession other2, _) = await _sessions.StartAsync("user-1", "ws-1");

        HttpResponseMessage response = await SendAsync(HttpMethod.Post, "api/auth/sessions/sign-out-others", Token("user-1", here.Id));

        Assert.Equal(2, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("signedOut").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, "api/auth/sessions", Token("user-1", here.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "api/auth/sessions", Token("user-1", other1.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "api/auth/sessions", Token("user-1", other2.Id))).StatusCode);
    }
}
