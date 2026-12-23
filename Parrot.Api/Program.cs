using MongoDB.Driver;
using OpenTelemetry.Metrics;
using Microsoft.Extensions.Options;
using Parrot.Application.Messaging;
using Parrot.Infrastructure.MessageBus;
using Parrot.Infrastructure.Messaging;
using Parrot.Infrastructure.Conversations;
using Parrot.Application.Conversations;
using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Anthropic;
using Parrot.Application.Agents;
using Parrot.Application.Auth;
using Parrot.Application.Email;
using Parrot.Application.FeatureFlags;
using Parrot.Application.Integrations;
using Parrot.Application.Integrations.BusinessEnrichment;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Profile;
using Parrot.Application.Storage;
using Parrot.Application.Utils;
using Parrot.Application.Customers;
using Parrot.Infrastructure.Agents;
using Parrot.Infrastructure.Customers;
using Parrot.Infrastructure.Auth;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Email;
using Parrot.Infrastructure.FeatureFlags;
using Parrot.Infrastructure.Realtime;
using Parrot.Infrastructure.SocialMediaIntegrations;
using Parrot.Infrastructure.Storage;
using Parrot.Api.Mcp;
using Parrot.Application.Payments;
using Parrot.Infrastructure.Payments;
using Parrot.Application.Tools;
using Parrot.Infrastructure.Tools;
using Parrot.Api.Middleware;
using Parrot.Api.Monitoring;
using Parrot.Api.OpenApi;
using Parrot.Api.Realtime;
using Parrot.Api.Security;
using Parrot.Api.Utils;
using Parrot.Application.BusinessSources;
using Parrot.Application.Workspaces;
using Parrot.Infrastructure.BusinessSources;
using Parrot.Infrastructure.Workspaces;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Every log line carries the request's trace id, so one id finds a message's
// whole journey. ParentId is left out; it is empty unless the caller sent a
// trace header, which Meta's webhooks don't.
builder.Logging.Configure(options =>
    options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId);

// Configuration
builder.Services.Configure<FrontendSettings>(builder.Configuration.GetSection(FrontendSettings.SectionName));
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection(JwtSettings.SectionName));
JwtSettings jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()
    ?? throw new InvalidOperationException("JwtSettings configuration is missing.");

if (!builder.Environment.IsDevelopment() &&
    jwtSettings.Secret is "YourSuperSecretKeyThatIsAtLeast32CharactersLong!")
{
    throw new InvalidOperationException(
        "JwtSettings:Secret must be changed from the default placeholder before running in a non-development environment.");
}

builder.Services.Configure<AuthSettings>(builder.Configuration.GetSection(AuthSettings.SectionName));
AuthSettings authSettings = builder.Configuration.GetSection(AuthSettings.SectionName).Get<AuthSettings>()
    ?? new AuthSettings();

// The fixed verification code stands in for the emailed one; letting it reach
// any other environment would let anyone confirm any address.
if (!builder.Environment.IsDevelopment() && !string.IsNullOrEmpty(authSettings.DevelopmentVerificationCode))
{
    throw new InvalidOperationException(
        "Auth:DevelopmentVerificationCode is set. It bypasses email verification and may only be configured for the Development environment.");
}

builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection(EmailSettings.SectionName));

// A bucket that has not been named yet must not take the whole API down with
// it: it is logged loudly at boot, and only uploads fail until it is set.
builder.Services.Configure<StorageSettings>(builder.Configuration.GetSection(StorageSettings.SectionName));
StorageSettings storageSettings = builder.Configuration.GetSection(StorageSettings.SectionName).Get<StorageSettings>()
    ?? new StorageSettings();
bool storageConfigured = !string.IsNullOrWhiteSpace(storageSettings.Bucket) &&
    !string.IsNullOrWhiteSpace(storageSettings.PublicBaseUrl);

builder.Services.Configure<WhatsAppSettings>(builder.Configuration.GetSection(WhatsAppSettings.SectionName));
builder.Services.AddWhatsAppCredentialProtection(builder.Configuration, builder.Environment.IsDevelopment());
builder.Services.AddScoped<IWhatsAppConnectionRepository, WhatsAppConnectionRepository>();
builder.Services.AddScoped<IBusinessSourceRepository, BusinessSourceRepository>();
builder.Services.AddScoped<ISnapshotPublisher, SnapshotPublisher>();
builder.Services.AddScoped<IConnectionSourceSyncService, ConnectionSourceSyncService>();
builder.Services.AddScoped<IBusinessSourceCredentialsService, BusinessSourceCredentialsService>();
builder.Services.AddScoped<IWhatsAppConnectionService, WhatsAppConnectionService>();
builder.Services.AddScoped<IWhatsAppCatalogueSyncService, WhatsAppCatalogueSyncService>();
builder.Services.Configure<FacebookSettings>(builder.Configuration.GetSection(FacebookSettings.SectionName));
builder.Services.Configure<TikTokSettings>(builder.Configuration.GetSection(TikTokSettings.SectionName));
builder.Services.Configure<InstagramSettings>(builder.Configuration.GetSection(InstagramSettings.SectionName));
builder.Services.Configure<KafkaSettings>(builder.Configuration.GetSection(KafkaSettings.SectionName));

// The AI orchestrator. Off by default: then agents are saved as drafts and
// nothing here calls out to it, but its events are still read if they arrive.
builder.Services.Configure<OmniAiSettings>(builder.Configuration.GetSection(OmniAiSettings.SectionName));
OmniAiSettings omniAiSettings = builder.Configuration.GetSection(OmniAiSettings.SectionName).Get<OmniAiSettings>()
    ?? new OmniAiSettings();
builder.Services.Configure<BrightDataSettings>(builder.Configuration.GetSection(BrightDataSettings.SectionName));
builder.Services.Configure<AnthropicSettings>(builder.Configuration.GetSection(AnthropicSettings.SectionName));
AnthropicSettings anthropicSettings = builder.Configuration.GetSection(AnthropicSettings.SectionName).Get<AnthropicSettings>()
    ?? new AnthropicSettings();

// Database
// The options are a singleton so the singleton factory below can share them;
// the context itself stays one per request. With scoped options, Development's
// startup validation refuses the factory and the API does not start.
// Both registrations use the same (capped) connection string, so they share one pool.
string apiPostgres = Parrot.Infrastructure.Data.PostgresConnections.Harden(
    builder.Configuration.GetConnectionString("DefaultConnection"), "parrot-api", Parrot.Infrastructure.Data.PostgresConnections.ApiPoolSize);
builder.Services.AddDbContext<ApplicationDbContext>(
    options => options.UseNpgsql(apiPostgres),
    contextLifetime: ServiceLifetime.Scoped,
    optionsLifetime: ServiceLifetime.Singleton);
// One commit for work that writes in several places, on the request's context (see IUnitOfWork).
builder.Services.AddScoped<Parrot.Application.Data.IUnitOfWork, Parrot.Infrastructure.Data.EfUnitOfWork>();
// Factory for singleton services (e.g. EfCustomerRepository) that create short-lived contexts.
builder.Services.AddDbContextFactory<ApplicationDbContext>(options =>
    options.UseNpgsql(apiPostgres),
    ServiceLifetime.Singleton);

// Identity
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    // NIST SP 800-63B: length, a breach lookup and a common-password list do
    // more than character-class rules, and are far easier on the person typing.
    // PasswordPolicyValidator below carries the rest of the policy.
    options.Password.RequireDigit = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredLength = authSettings.MinimumPasswordLength;
    options.Password.RequiredUniqueChars = 4;
    options.User.RequireUniqueEmail = true;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;

    // Six digits typed into the app rather than a long token carried in a link:
    // the same code works on whichever device the person is signing up from.
    options.Tokens.EmailConfirmationTokenProvider = TokenOptions.DefaultEmailProvider;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders()
.AddPasswordValidator<PasswordPolicyValidator>();

// JWT + Google OAuth Authentication
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultSignInScheme = "ExternalCookies";
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidAudience = jwtSettings.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Secret)),
        ClockSkew = TimeSpan.Zero,
    };

    // Browsers cannot set headers on a WebSocket, so SignalR sends the token
    // in the query string. Accept it there for the hub path only.
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            string? token = context.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(Parrot.Api.Realtime.MessagingHub.Path))
                context.Token = token;
            return Task.CompletedTask;
        },
        // Why Omni's calls to /api/internal were turned away; the responses are unchanged.
        OnAuthenticationFailed = ctx =>
        {
            Parrot.Api.Security.InternalAuthLog.AuthenticationFailed(ctx);
            return Task.CompletedTask;
        },
        OnForbidden = ctx =>
        {
            Parrot.Api.Security.InternalAuthLog.Forbidden(ctx);
            return Task.CompletedTask;
        },
        // Return 404 for unauthenticated requests so the endpoint's existence
        // is not revealed to anonymous callers.
        OnChallenge = async ctx =>
        {
            Parrot.Api.Security.InternalAuthLog.Challenged(ctx);
            ctx.HandleResponse();
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.WriteAsync("{\"message\":\"Not found.\"}");
        },
    };
})
.AddCookie("ExternalCookies", options =>
{
    options.ExpireTimeSpan = TimeSpan.FromMinutes(5);
})
.AddGoogle(options =>
{
    options.SignInScheme = "ExternalCookies";
    options.ClientId = builder.Configuration["GoogleOAuth:ClientId"] ?? throw new InvalidOperationException("GoogleOAuth:ClientId is not configured.");
    options.ClientSecret = builder.Configuration["GoogleOAuth:ClientSecret"] ?? throw new InvalidOperationException("GoogleOAuth:ClientSecret is not configured.");
    options.CallbackPath = "/signin-google";
    options.Scope.Add("email");
    options.Scope.Add("profile");
    // Log the exact client_id and redirect_uri the middleware sends to Google so live logs can
    // confirm they match Google Cloud Console without guessing at config values.
    // client_id is a public value; redirect_uri is a URL — neither is a secret.
    options.Events.OnRedirectToAuthorizationEndpoint = context =>
    {
        ILogger logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Parrot.Api.Auth.GoogleSso");
        string sentClientId = "(missing)";
        string sentRedirectUri = "(missing)";
        foreach (string part in new Uri(context.RedirectUri).Query.TrimStart('?').Split('&'))
        {
            string[] kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] == "client_id") sentClientId = Uri.UnescapeDataString(kv[1]);
            if (kv[0] == "redirect_uri") sentRedirectUri = Uri.UnescapeDataString(kv[1]);
        }
        logger.LogInformation(
            "Google OAuth dispatching browser to Google. SentClientId={SentClientId} SentRedirectUri={SentRedirectUri}",
            sentClientId,
            sentRedirectUri);
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    // Log and absorb failures that come back from Google (wrong secret, access denied, etc.)
    // so they appear in CloudWatch and the user lands on /login rather than a 500.
    options.Events.OnRemoteFailure = context =>
    {
        ILogger logger = context.HttpContext.RequestServices
            .GetRequiredService<ILoggerFactory>()
            .CreateLogger("Parrot.Api.Auth.GoogleSso");
        string frontend = context.HttpContext.RequestServices
            .GetRequiredService<IOptions<FrontendSettings>>().Value.BaseUrl;
        logger.LogWarning(
            "Google OAuth remote failure. Error={Error} ErrorDescription={ErrorDescription} Failure={Failure}",
            context.Request.Query["error"].ToString(),
            context.Request.Query["error_description"].ToString(),
            context.Failure?.Message ?? "(none)");
        context.Response.Redirect(Parrot.Api.Security.MobileSsoCodes.ChallengeOf(context.Properties) is null
            ? $"{frontend}/login?error=sso_failed"
            : Parrot.Api.Security.MobileSsoCodes.ErrorRedirect("sso_failed"));
        context.HandleResponse();
        return Task.CompletedTask;
    };
});

// Facebook sign-in, once a Facebook app is configured (FacebookOAuth:AppId and AppSecret). Unlike Google's it is
// optional: without it the API starts as before and /api/auth/sso/facebook says it is unavailable. Only
// public_profile and email are asked for, which need no Meta App Review.
string? facebookAppId = builder.Configuration["FacebookOAuth:AppId"];
string? facebookAppSecret = builder.Configuration["FacebookOAuth:AppSecret"];
if (!string.IsNullOrWhiteSpace(facebookAppId) && !string.IsNullOrWhiteSpace(facebookAppSecret))
{
    builder.Services.AddAuthentication().AddFacebook(options =>
    {
        options.SignInScheme = "ExternalCookies";
        options.AppId = facebookAppId;
        options.AppSecret = facebookAppSecret;
        options.CallbackPath = "/signin-facebook";
        options.Scope.Add("email");
        options.Fields.Add("name");
        options.Fields.Add("email");
        // Cancelling on Facebook's screen (or any failure there) comes back to the login page with a message,
        // not the framework's error page.
        options.Events.OnRemoteFailure = context =>
        {
            string frontend = context.HttpContext.RequestServices
                .GetRequiredService<Microsoft.Extensions.Options.IOptions<Parrot.Application.Auth.FrontendSettings>>().Value.BaseUrl;
            // Started in the phone app: back to the app, not the web's login page.
            context.Response.Redirect(Parrot.Api.Security.MobileSsoCodes.ChallengeOf(context.Properties) is null
                ? $"{frontend}/login?error=facebook_failed"
                : Parrot.Api.Security.MobileSsoCodes.ErrorRedirect("facebook_failed"));
            context.HandleResponse();
            return Task.CompletedTask;
        };
    });
}

// The one policy only a service token satisfies (scope agent:service); every
// other endpoint keeps its plain [Authorize].
builder.Services.AddServiceScopePolicy();

// nginx terminates TLS and is the only route to this port, so the last hop of
// X-Forwarded-For is the client. Without this every request arrives from the
// proxy's address and all users share a single rate-limit bucket.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Rate Limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // A rejected request used to come back as a bare 429 with no body, so the
    // client had nothing to show. Answer in the same shape every other error
    // uses, with the wording for the page that was hit.
    options.OnRejected = async (ctx, cancellationToken) =>
    {
        HttpContext http = ctx.HttpContext;
        bool resend = http.Request.Path.StartsWithSegments("/api/auth/resend-verification", StringComparison.OrdinalIgnoreCase)
            || http.Request.Path.StartsWithSegments("/api/auth/two-factor/resend", StringComparison.OrdinalIgnoreCase);

        ErrorResponse body = new ErrorResponse
        {
            ErrorCode = "RATE_LIMITED",
            Message = resend
                ? "Too many codes requested. Wait a few minutes, then try again."
                : "Too many attempts. Wait a few minutes, then try again.",
        };

        http.Response.ContentType = "application/json";
        await http.Response.WriteAsync(
            JsonSerializer.Serialize(body, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }),
            cancellationToken);
    };

    static FixedWindowRateLimiterOptions PerIp(int permitLimit, int windowMinutes) =>
        new FixedWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromMinutes(windowMinutes),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        };

    // 5 registrations per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.Register, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(5, 15)));

    // 10 login attempts per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.Login, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(10, 15)));

    // 10 verify-email attempts per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.VerifyEmail, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(10, 15)));

    // 3 resend-verification emails per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.ResendVerification, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(3, 15)));

    // Sign-in code resends: each sign-in is already held to 5, 20 seconds apart (TwoFactorService), so this only stops
    // a flood. Per IP, an office signing in together shares it, which is why it isn't the 3 of resend-verification.
    options.AddPolicy(RateLimitPolicies.TwoFactorResend, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(20, 15)));

    // Sign-in codes checked: wrong ones lock the account as wrong passwords do, so guessing is held there; this is
    // its own budget so a busy office's log-ins don't use up its code checks.
    options.AddPolicy(RateLimitPolicies.TwoFactorVerify, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(30, 15)));

    // 3 forgot-password requests per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.ForgotPassword, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(3, 15)));

    // 5 reset-password attempts per IP per 15 minutes
    options.AddPolicy(RateLimitPolicies.ResetPassword, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(5, 15)));

    // 5 change-password attempts per IP per 15 minutes
    // Refreshing is routine (every few minutes per open tab or phone), so the cap is generous: 120 per IP per
    // 15 minutes leaves room for an office behind one address, and still stops guessing refresh tokens.
    options.AddPolicy(RateLimitPolicies.Refresh, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(120, 15)));

    options.AddPolicy(RateLimitPolicies.ChangePassword, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(5, 15)));

    // Turning two-factor on and off: setting it up is two or three calls (password, a mistyped code, the code), so
    // 15 per IP per 15 minutes. Wrong passwords and codes are held back by the account's lockout as well.
    options.AddPolicy(RateLimitPolicies.TwoFactorSettings, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(15, 15)));

    // Uploads write to object storage, so they are capped. The limiter runs before authentication, so the
    // partition is the IP: 60 files per minute leaves room for an office behind one address.
    options.AddPolicy(RateLimitPolicies.FileSend, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));

    // The public checkout page: 60 reads or Pay presses per IP per minute. Each one prices the order
    // live from the catalog, so a link being hammered mustn't load the catalog for everyone.
    options.AddPolicy(RateLimitPolicies.Checkout, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));

    // 20 invite emails (new or resent) per owner per hour. Per account, not per
    // IP: sending needs a session, and every email goes to someone else's inbox.
    options.AddPolicy(RateLimitPolicies.TeamInvite, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                ?? ctx.User.FindFirst("sub")?.Value
                ?? ctx.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => PerIp(20, 60)));

    // 60 "Test as a customer" messages per person per 10 minutes: each one is a model call on the AI service.
    options.AddPolicy(RateLimitPolicies.AgentTest, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                ?? ctx.User.FindFirst("sub")?.Value
                ?? ctx.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => PerIp(60, 10)));

    // 10 test pushes per person per 10 minutes: enough to try things, not enough to buzz a phone all day.
    options.AddPolicy(RateLimitPolicies.PushTest, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                ?? ctx.User.FindFirst("sub")?.Value
                ?? ctx.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
            _ => PerIp(10, 10)));

    // 20 profile or logo image uploads per IP per 10 minutes
    options.AddPolicy(RateLimitPolicies.ImageUpload, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => PerIp(20, 10)));

    // 1000 WhatsApp webhook deliveries per IP per minute (Meta sends bursts)
    options.AddPolicy(RateLimitPolicies.WhatsAppWebhook, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 1000,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));

    // 1000 Facebook webhook deliveries per IP per minute (Meta sends bursts)
    options.AddPolicy(RateLimitPolicies.FacebookWebhook, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 1000,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));

    // 1000 Instagram webhook deliveries per IP per minute, as for Facebook
    options.AddPolicy(RateLimitPolicies.InstagramWebhook, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 1000,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));

    // 1000 TikTok webhook deliveries per IP per minute
    options.AddPolicy(RateLimitPolicies.TikTokWebhook, ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 1000,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0,
            }));
});

// Monitoring: every request is timed and counted by MonitoringMiddleware;
// [Monitor] on a controller or action names it and sets its slow threshold.
builder.Services.Configure<MonitoringOptions>(builder.Configuration.GetSection(MonitoringOptions.SectionName));
builder.Services.AddMetrics();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<RequestMetrics>();
builder.Services.AddSingleton<MonitoringStore>();

// Message processing metrics (the Parrot.Messaging meter) and HTTP metrics, on
// /metrics for Prometheus. nginx keeps /metrics off the public site.
builder.Services.AddOpenTelemetry().WithMetrics(metrics => metrics
    .AddAspNetCoreInstrumentation()
    .AddMeter(MessageMetrics.MeterName)
    .AddMeter(ToolMetrics.MeterName)
    .AddPrometheusExporter());

// Services
builder.Services.AddScoped<IJwtHelper, JwtHelper>();
builder.Services.AddScoped<IAgentRepository, AgentRepository>();
builder.Services.AddScoped<IAgentService, AgentService>();
builder.Services.AddScoped<IConnectionRepository, ConnectionRepository>();
builder.Services.AddScoped<IConnectionService, ConnectionService>();
builder.Services.AddSingleton<ICustomerRepository, EfCustomerRepository>();
builder.Services.AddScoped<CustomerService>();
builder.Services.AddSingleton<Parrot.Application.Tasks.IWorkTaskRepository, Parrot.Infrastructure.Tasks.EfWorkTaskRepository>();
builder.Services.AddScoped<Parrot.Application.Tasks.ITaskAgentDirectory, Parrot.Infrastructure.Agents.OmniAiTaskAgentDirectory>();
builder.Services.AddScoped<Parrot.Application.Tasks.TaskService>();
builder.Services.AddSingleton<Parrot.Application.Tasks.ITaskQuestionRepository, Parrot.Infrastructure.Tasks.EfTaskQuestionRepository>();
builder.Services.AddScoped<Parrot.Application.Tasks.TaskQuestionService>();
builder.Services.AddScoped<Parrot.Application.Agents.AgentTestService>();
builder.Services.AddScoped<IAiOperationsService, AiOperationsService>();

// Calls to the orchestrator carry a short-lived service token for the owner.
// The base address is only set when it parses; the client refuses to call
// out while the orchestrator is off, so a blank URL costs nothing at boot.
builder.Services.AddScoped<IServiceTokenFactory, ServiceTokenFactory>();

builder.Services.AddOptions<CatalogClientSettings>()
    .BindConfiguration(CatalogClientSettings.SectionName);
builder.Services.AddHttpClient<ICatalogImportClient, HttpCatalogImportClient>((sp, client) =>
{
    string? rawUrl = sp.GetRequiredService<IOptions<CatalogClientSettings>>().Value.BaseUrl;
    if (Uri.TryCreate(rawUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
});

// The agent's tools over MCP (/api/mcp): live prices and stock from the catalog. Each call
// is answered with a five-minute catalog:ai-tools token for the agent's workspace.
builder.Services.AddHttpClient<ICatalogToolsClient, HttpCatalogToolsClient>((sp, client) =>
{
    string? rawUrl = sp.GetRequiredService<IOptions<CatalogClientSettings>>().Value.BaseUrl;
    if (Uri.TryCreate(rawUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
});
builder.Services.AddAgentTools();
// Checkouts (create_cart) and their payment links: the platform's Accelerate account, whose keys
// come from the environment (Payments__Accelerate__PublicKey / SecretKey), never a committed file.
builder.Services.AddOptions<PaymentSettings>().BindConfiguration(PaymentSettings.SectionName);
builder.Services.AddSingleton<AccelerateSession>();
builder.Services.AddHttpClient<IPaymentProvider, AccelerateClient>((sp, client) =>
{
    string? rawUrl = sp.GetRequiredService<IOptions<PaymentSettings>>().Value.Accelerate.BaseUrl;
    if (Uri.TryCreate(rawUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
});
builder.Services.AddSingleton<IPaymentOrderRepository, EfPaymentOrderRepository>();
builder.Services.AddSingleton<IWorkspacePaymentSettingsRepository, EfWorkspacePaymentSettingsRepository>();
builder.Services.AddScoped<WorkspacePaymentSettingsService>();
// Tools: the apps a workspace connects for its agents, and which agents may use them.
builder.Services.AddSingleton<IToolConnectionRepository, EfToolConnectionRepository>();
builder.Services.AddSingleton<IAgentBookingToolRepository, EfAgentBookingToolRepository>();
builder.Services.AddScoped<WorkspaceToolsService>();
builder.Services.AddScoped<ToolSetupService>();
// Each tool's own part of connecting; a new tool is its connector plus a line here.
builder.Services.AddScoped<IToolConnector, GoogleCalendarConnector>();
builder.Services.AddScoped<IToolConnector, CalendlyConnector>();
builder.Services.AddScoped<IToolConnector, CalComConnector>();
builder.Services.AddScoped<BookingLinkService>();
builder.Services.AddScoped<CalComBookingService>();
builder.Services.AddSingleton<IToolCredentialProtector, ToolCredentialProtector>();
// Google Calendar uses login's Google client and returns people to the web app. Off unless turned on. Nothing here
// can stop the API starting: a value it can't use (even "yes" for Enabled) leaves Google Calendar off, and the
// startup line "tools.google_calendar" says why.
builder.Services.AddOptions<GoogleCalendarSettings>()
    .Configure(settings =>
    {
        settings.Enabled = bool.TryParse(builder.Configuration[$"{GoogleCalendarSettings.SectionName}:Enabled"], out bool enabled) && enabled;
        settings.ClientId = builder.Configuration["GoogleOAuth:ClientId"];
        settings.ClientSecret = builder.Configuration["GoogleOAuth:ClientSecret"];
        settings.WebBaseUrl = builder.Configuration["FrontendSettings:BaseUrl"];
    });
// Google calls are retried when Google is busy (GoogleRetryPolicy) and measured on the Parrot.Tools meter.
builder.Services.AddHttpClient<IGoogleOAuthClient, GoogleOAuthClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .AddHttpMessageHandler(() => new ToolRetryHandler(new GoogleRetryPolicy()));
builder.Services.AddScoped<IGoogleAccessTokens, GoogleAccessTokens>();
builder.Services.AddScoped<ICalComAccessTokens, CalComAccessTokens>();
// Events the team adds from conversations to the workspace's Google Calendar.
builder.Services.AddSingleton<ICalendarEventRepository, EfCalendarEventRepository>();
builder.Services.AddScoped<BookingJournal>();
builder.Services.AddScoped<CalendarEventService>();
builder.Services.AddScoped<IAgentSchedulingProvider, WorkspaceSchedulingProvider>();
// The booking tools an agent can use; a new one is its service plus a line here.
builder.Services.AddScoped<ISchedulingProvider>(services => services.GetRequiredService<CalendarEventService>());
builder.Services.AddScoped<ISchedulingProvider>(services => services.GetRequiredService<BookingLinkService>());
builder.Services.AddScoped<ISchedulingProvider>(services => services.GetRequiredService<CalComBookingService>());
builder.Services.AddScoped<SchedulingService>();
builder.Services.AddScoped<Parrot.Application.Payments.IBookingSlots, Parrot.Application.Tools.BookingSlots>();
builder.Services.AddHttpClient<IGoogleCalendarClient, GoogleCalendarClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .AddHttpMessageHandler(() => new ToolRetryHandler(new GoogleRetryPolicy()));
// Calendly: the workspace signs in with its own Calendly client (separate from Google login). Off unless turned on.
// Nothing here stops the API starting: a missing value leaves Calendly off, and the startup line says why.
builder.Services.AddOptions<CalendlySettings>()
    .Configure(settings =>
    {
        settings.Enabled = bool.TryParse(builder.Configuration[$"{CalendlySettings.SectionName}:Enabled"], out bool enabled) && enabled;
        settings.ClientId = builder.Configuration[$"{CalendlySettings.SectionName}:ClientId"];
        settings.ClientSecret = builder.Configuration[$"{CalendlySettings.SectionName}:ClientSecret"];
        settings.WebBaseUrl = builder.Configuration["FrontendSettings:BaseUrl"];
    });
builder.Services.AddHttpClient<ICalendlyOAuthClient, CalendlyOAuthClient>(client => client.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient<ICalendlyClient, CalendlyClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});
builder.Services.AddScoped<ICalendlyAccessTokens, CalendlyAccessTokens>();
// Cal.com: the workspace signs in with Parrot's own Cal.com OAuth client. Off unless turned on, and like Calendly,
// nothing here stops the API starting: a missing value leaves Cal.com off, and the startup line says why.
builder.Services.AddOptions<CalComSettings>()
    .Configure(settings =>
    {
        settings.Enabled = bool.TryParse(builder.Configuration[$"{CalComSettings.SectionName}:Enabled"], out bool enabled) && enabled;
        settings.ClientId = builder.Configuration[$"{CalComSettings.SectionName}:ClientId"];
        settings.ClientSecret = builder.Configuration[$"{CalComSettings.SectionName}:ClientSecret"];
        settings.WebBaseUrl = builder.Configuration["FrontendSettings:BaseUrl"];
    });
// Cal.com calls are retried only where that's safe (CalComRetryPolicy) and measured on the Parrot.Tools meter.
builder.Services.AddHttpClient<ICalComOAuthClient, CalComOAuthClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .AddHttpMessageHandler(() => new ToolRetryHandler(new CalComRetryPolicy()));
builder.Services.AddHttpClient<ICalComClient, CalComClient>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(15);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
}).AddHttpMessageHandler(() => new ToolRetryHandler(new CalComRetryPolicy()));
builder.Services.AddSingleton<CheckoutTokens>();
builder.Services.AddSingleton<CheckoutLinks>();
builder.Services.AddScoped<CheckoutService>();
builder.Services.AddHttpClient<ICatalogStockClient, HttpCatalogStockClient>((sp, client) =>
{
    string? rawUrl = sp.GetRequiredService<IOptions<CatalogClientSettings>>().Value.BaseUrl;
    if (Uri.TryCreate(rawUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
});
builder.Services.AddScoped<IPaymentNotifier, TaskPaymentNotifier>();
builder.Services.AddSingleton<IPaymentConversationLookup, MongoPaymentConversationLookup>();
builder.Services.AddScoped<PaymentConfirmationService>();
builder.Services.AddHostedService<Parrot.Api.Realtime.PaymentExpiryService>();
// Warns about database sessions left idle inside a transaction, from any service (see IdleTransactionMonitor).
if (builder.Configuration.GetValue("Database:IdleTransactionCheck", true))
    builder.Services.AddHostedService<Parrot.Api.Monitoring.IdleTransactionMonitor>();

builder.Services.AddHttpClient<IAgentOrchestratorClient, AgentOrchestratorClient>(client =>
{
    if (Uri.TryCreate(omniAiSettings.BaseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.Timeout = TimeSpan.FromSeconds(Math.Max(1, omniAiSettings.TimeoutSeconds));
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
}).AddHttpMessageHandler(sp => new ThirdPartyCallLogger("Omni-AI", sp.GetRequiredService<ILogger<ThirdPartyCallLogger>>()));
// The AI service's waiting list, called as the signed-in person. An inbox list load can wait on it, so its reads give
// up after OmniWaitingListClient.ShortTimeout and nothing shows as waiting; an answer may take as long as a turn.
builder.Services.AddHttpClient<IWaitingListClient, OmniWaitingListClient>(client =>
{
    if (Uri.TryCreate(omniAiSettings.BaseUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? baseUrl))
        client.BaseAddress = baseUrl;
    client.Timeout = TimeSpan.FromSeconds(Math.Max(1, omniAiSettings.TimeoutSeconds));
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
}).AddHttpMessageHandler(sp => new ThirdPartyCallLogger("Omni-AI", sp.GetRequiredService<ILogger<ThirdPartyCallLogger>>()));
// The orientation service (voice, through ElevenLabs); a separate service from the orchestrator for now.
builder.Services.AddHttpClient<IOrientationClient, OrientationClient>(client =>
{
    if (Uri.TryCreate(omniAiSettings.OrientationUrl?.TrimEnd('/') + "/", UriKind.Absolute, out Uri? orientationUrl))
        client.BaseAddress = orientationUrl;
    client.Timeout = TimeSpan.FromSeconds(30);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
}).AddHttpMessageHandler(sp => new ThirdPartyCallLogger("Omni-AI orientation", sp.GetRequiredService<ILogger<ThirdPartyCallLogger>>()));
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<TwoFactorService>();
// Signed-in devices and their refresh tokens (AuthSessions); the client says what it is in X-Yara-Client / X-Yara-Device.
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IAuthSessionRepository, Parrot.Infrastructure.Auth.EfAuthSessionRepository>();
builder.Services.AddScoped<IAuthClientContext, Parrot.Api.Security.HttpAuthClientContext>();
builder.Services.AddScoped<AuthSessions>();
// Fingerprint log-in: phones trusted to sign their person in with a device token (TrustedDevices).
builder.Services.AddSingleton<ITrustedDeviceRepository, Parrot.Infrastructure.Auth.EfTrustedDeviceRepository>();
builder.Services.AddScoped<TrustedDevices>();
// Google and Facebook sign-in from the phone app: the one-time code it trades for its session.
builder.Services.AddSingleton<Parrot.Api.Security.MobileSsoCodes>();
builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<IWorkspaceRepository, WorkspaceRepository>();
builder.Services.AddScoped<Parrot.Application.Wallets.IWalletRepository, Parrot.Infrastructure.Wallets.EfWalletRepository>();
builder.Services.AddScoped<Parrot.Application.Wallets.WalletService>();
builder.Services.AddScoped<IWorkspaceService, WorkspaceService>();
builder.Services.AddScoped<Parrot.Application.Teams.ITeamRepository, Parrot.Infrastructure.Teams.TeamRepository>();
builder.Services.AddScoped<Parrot.Application.Teams.IWorkspaceConnectionDirectory, Parrot.Infrastructure.Teams.WorkspaceConnectionDirectory>();
builder.Services.AddScoped<Parrot.Application.Teams.IWorkspaceAccessService, Parrot.Application.Teams.WorkspaceAccessService>();
// Tells every API instance to forget a cached access answer the moment one forgets it.
builder.Services.AddSingleton<Parrot.Api.Realtime.RedisAccessCacheBroadcast>();
builder.Services.AddSingleton<Parrot.Application.Teams.IAccessCacheBroadcast>(sp => sp.GetRequiredService<Parrot.Api.Realtime.RedisAccessCacheBroadcast>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<Parrot.Api.Realtime.RedisAccessCacheBroadcast>());
builder.Services.AddScoped<Parrot.Application.Teams.ITeamService, Parrot.Application.Teams.TeamService>();
// The activity log: what people change in a business, who and where from (see AuditTrail).
builder.Services.AddScoped<Parrot.Application.Audit.IAuditEventStore, Parrot.Infrastructure.Audit.EfAuditEventStore>();
builder.Services.AddScoped<Parrot.Application.Audit.AuditTrail>();
builder.Services.AddScoped<Parrot.Application.Audit.IAuditTrail>(sp => sp.GetRequiredService<Parrot.Application.Audit.AuditTrail>());
builder.Services.AddScoped<Parrot.Application.Audit.InviteExpiries>();
builder.Services.AddHostedService<Parrot.Api.Realtime.InviteExpiryLogService>();
builder.Services.AddScoped<Parrot.Application.Conversations.InboxActivity>();
builder.Services.AddScoped<Parrot.Application.Payments.OrderActivity>();
builder.Services.AddSingleton<Parrot.Application.Teams.InviteTokens>();
builder.Services.AddScoped<Parrot.Application.Teams.IInviteSignUpService, Parrot.Application.Teams.InviteSignUpService>();

// This is the only line that knows which object store is in play. Swapping S3
// for another vendor means changing what IObjectStorage resolves to here and
// adding an implementation under Infrastructure — nothing above it moves.
if (string.Equals(storageSettings.Provider, "S3", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton<IObjectStorage, S3ObjectStorage>();
    builder.Services.AddSingleton<IPrivateObjectStorage, S3PrivateObjectStorage>();
}
else
{
    throw new InvalidOperationException(
        $"Storage:Provider '{storageSettings.Provider}' is not supported. Known providers: S3.");
}

builder.Services.AddScoped<IImageService, ImageService>();
builder.Services.AddSingleton<Parrot.Api.Media.MediaLinks>();
// The week-long links in the MessagePersisted a teammate's or the AI's reply publishes.
builder.Services.AddSingleton<Parrot.Application.Messaging.IMediaLinkSigner, Parrot.Infrastructure.Storage.MediaLinkSigner>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IFeatureFlagService, FeatureFlagService>();
builder.Services.AddScoped<IEmailService, EmailService>();
builder.Services.AddHttpClient<IPasswordBreachChecker, PwnedPasswordsBreachChecker>(client =>
{
    client.BaseAddress = new Uri("https://api.pwnedpasswords.com/");
    client.Timeout = TimeSpan.FromSeconds(3);
    client.DefaultRequestHeaders.Add("Add-Padding", "true");
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Parrot-CRM");
});

// Webhooks publish straight to Kafka and wait for it to confirm. One producer
// for the whole process; the publisher is scoped like the webhook services.
builder.Services.AddSingleton<IMessageBus, KafkaMessageBus>();
builder.Services.AddScoped<InboundMessagePublisher>();
builder.Services.AddScoped<IWhatsAppWebhookService, WhatsAppWebhookService>();
builder.Services.AddScoped<IFacebookWebhookService, FacebookWebhookService>();
builder.Services.AddScoped<IFacebookConnectionRepository, FacebookConnectionRepository>();
builder.Services.AddScoped<ITikTokConnectionRepository, TikTokConnectionRepository>();
builder.Services.AddScoped<IFacebookConnectionService, FacebookConnectionService>();
builder.Services.AddScoped<ITikTokConnectionService, TikTokConnectionService>();
builder.Services.AddScoped<ITikTokWebhookService, TikTokWebhookService>();
builder.Services.AddHttpClient<ITikTokApiClient, TikTokApiClient>();
builder.Services.AddScoped<IInstagramWebhookService, InstagramWebhookService>();
builder.Services.AddScoped<IInstagramConnectionRepository, InstagramConnectionRepository>();
builder.Services.AddScoped<IInstagramConnectionService, InstagramConnectionService>();
// No request logging: the token renewal call carries the token in its URL.
builder.Services.AddHttpClient<IInstagramAccountApi, InstagramAccountApi>().RemoveAllLoggers();
builder.Services.AddScoped<InstagramTokenRenewer>();
builder.Services.AddHostedService<Parrot.Api.Realtime.InstagramTokenRenewalService>();
builder.Services.AddScoped<RequestContext>();
builder.Services.AddScoped<IRequestContext>(sp => sp.GetRequiredService<RequestContext>());
builder.Services.AddScoped(typeof(IAppLogger<>), typeof(AppLogger<>));
builder.Services.AddHttpClient<IBrightDataScraperService, BrightDataScraperService>(c =>
    c.BaseAddress = new Uri("https://api.brightdata.com/"));
builder.Services.AddSingleton(new AnthropicClient { ApiKey = anthropicSettings.ApiKey });
builder.Services.AddScoped<IBusinessProfileEnrichmentService, BusinessProfileEnrichmentService>();

builder.Services.Configure<MongoDbSettings>(builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.AddSingleton<IMongoClient>(sp => new MongoClient(sp.GetRequiredService<IOptions<MongoDbSettings>>().Value.ConnectionString));
builder.Services.AddSingleton<IMessageDocumentMapper, WhatsAppMessageDocumentMapper>();
builder.Services.AddSingleton<IMessageDocumentMapper, FacebookMessageDocumentMapper>();
builder.Services.AddSingleton<IMessageDocumentMapper, TikTokMessageDocumentMapper>();
builder.Services.AddSingleton<IMessageDocumentMapper, InstagramMessageDocumentMapper>();
builder.Services.AddSingleton<IMessageDocumentMapperFactory, MessageDocumentMapperFactory>();
builder.Services.AddSingleton<IConversationStore, MongoConversationStore>();
builder.Services.Configure<InboxSettings>(builder.Configuration.GetSection(InboxSettings.SectionName));
builder.Services.AddSingleton<IConversationReadStore, MongoConversationReadStore>();
builder.Services.AddSingleton<IConversationFlagStore, MongoConversationFlagStore>();
builder.Services.AddSingleton<IHumanTakeoverStore, MongoHumanTakeoverStore>();
builder.Services.AddSingleton<IConversationNoteStore, MongoConversationNoteStore>();
builder.Services.AddSingleton<Parrot.Application.SavedReplies.ISavedReplyRepository, Parrot.Infrastructure.SavedReplies.MongoSavedReplyRepository>();
builder.Services.AddScoped<Parrot.Application.SavedReplies.SavedReplyService>();
// Creating the store at startup is what fixes the unread baseline at the deploy, not at the first request.
builder.Services.AddHostedService<Parrot.Api.Realtime.UnreadBaselineInitializer>();
builder.Services.AddSingleton<IReplySendTimes, MongoReplySendTimes>();
builder.Services.AddSingleton<IDeliveryReceipts, MongoDeliveryReceipts>();
builder.Services.AddSingleton<IMessageHistory, MongoMessageHistory>();

// Replies are numbered from the same per-conversation counter the worker uses.
builder.Services.AddSingleton<IConversationSequence, MongoConversationSequence>();

// Registers every "_t" discriminator before the API reads anything from the collection.
Parrot.Domain.Entities.Messages.MessageSerializationRegistry.Register();
builder.Services.AddScoped<TikTokAccessTokens>();
builder.Services.AddScoped<TikTokReplyService>();
builder.Services.AddScoped<ConversationService>();
builder.Services.AddScoped<MessageAuthors>();
builder.Services.AddScoped<ChannelReadReceipts>();
builder.Services.AddSingleton<IVoiceTranscoder, FfmpegVoiceTranscoder>();
builder.Services.AddHttpClient<IWhatsAppSender, WhatsAppSender>();
builder.Services.AddHttpClient<IFacebookSender, FacebookSender>();
builder.Services.AddHttpClient<IInstagramSender, InstagramSender>();
if (builder.Configuration.GetValue<bool>("WhatsApp:MockCatalogue"))
    builder.Services.AddSingleton<IMetaCatalogueClient, MockMetaCatalogueClient>();
else
    builder.Services.AddHttpClient<IMetaCatalogueClient, MetaCatalogueClient>();

// Realtime: Redis is only the registry of who is online, never a message store.
builder.Services.AddRedis(builder.Configuration);
builder.Services.AddSignalR()
    // Same wire format as the bus (platform as text, camelCase), so a pushed
    // message and the history API's look identical to the client.
    .AddJsonProtocol(options => options.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));
builder.Services.AddSingleton<Parrot.Api.Realtime.MessagePersistedRouter>();
builder.Services.AddSingleton<IReceiptNotifier, Parrot.Api.Realtime.HubReceiptNotifier>();
// The bell (UserNotifications) and push to phones. Push is sent only with a Firebase service account configured
// (Firebase__ServiceAccountJson or Firebase__ServiceAccountPath); without one, notifications reach the bell only.
builder.Services.AddSingleton<Parrot.Application.Notifications.INotificationRepository, Parrot.Infrastructure.Notifications.EfNotificationRepository>();
builder.Services.AddSingleton<Parrot.Application.Notifications.INotificationLive, Parrot.Api.Realtime.HubNotificationLive>();
builder.Services.AddSingleton<Parrot.Application.Notifications.IPushSender>(sp =>
{
    if (Parrot.Infrastructure.Notifications.FirebaseSettings.ReadJson(builder.Configuration) is not { } firebaseKey) return new Parrot.Application.Notifications.NoPushSender();
    ILogger<Parrot.Infrastructure.Notifications.FirebasePushSender> pushLog = sp.GetRequiredService<ILogger<Parrot.Infrastructure.Notifications.FirebasePushSender>>();
    try
    {
        return new Parrot.Infrastructure.Notifications.FirebasePushSender(firebaseKey, pushLog);
    }
    catch (Exception ex)
    {
        // A key that isn't a service account's JSON: the API still runs, with the bell only.
        pushLog.LogError("notifications.push_key_invalid Error={Error}; fix FIREBASE_SERVICE_ACCOUNT_JSON", ex.GetType().Name);
        return new Parrot.Application.Notifications.NoPushSender();
    }
});
builder.Services.AddSingleton<Parrot.Application.Notifications.NotificationService>();
// A customer's message: a new conversation into the bell and onto phones; more messages into the bell.
builder.Services.AddScoped<Parrot.Application.Notifications.ChatNotifier>();
// A teammate's question: into the bell and onto the phone, then to the live screens.
builder.Services.AddSingleton<Parrot.Api.Realtime.HubTaskQuestionNotifier>();
builder.Services.AddSingleton<Parrot.Application.Tasks.ITaskQuestionNotifier>(sp => new Parrot.Application.Notifications.NotifyingTaskQuestionNotifier(
    sp.GetRequiredService<Parrot.Api.Realtime.HubTaskQuestionNotifier>(),
    sp.GetRequiredService<Parrot.Application.Notifications.NotificationService>(),
    sp.GetRequiredService<ILogger<Parrot.Application.Notifications.NotifyingTaskQuestionNotifier>>()));
builder.Services.AddHostedService<Parrot.Api.Realtime.RealtimeDeliveryService>();
builder.Services.AddSingleton<Parrot.Api.Realtime.MessageSettledRouter>();
builder.Services.AddHostedService<Parrot.Api.Realtime.MessageSettledDeliveryService>();
builder.Services.Configure<Parrot.Application.Conversations.OutboundSettings>(builder.Configuration.GetSection(Parrot.Application.Conversations.OutboundSettings.SectionName));
builder.Services.AddSingleton<IOutboundJobPublisher, Parrot.Infrastructure.MessageBus.KafkaOutboundJobPublisher>();

// A teammate's reply from the inbox goes to messages.persisted as TenantToUser, so Omni-AI knows what the
// business told the customer. The realtime gateway reads it too; the inbox already has the reply by its id.
builder.Services.AddSingleton<IMessagePersistedPublisher, KafkaMessagePersistedPublisher>();
builder.Services.AddSingleton<ITenantIdLookup, EfTenantIdLookup>();

// What the orchestrator's agents did, kept per event in MongoDB and pushed
// to the owner's connections as it arrives; the AI Operations screens read it.
builder.Services.AddSingleton<IAgentActivityStore, MongoAgentActivityStore>();
// Narrows every push to the people allowed to see it.
builder.Services.AddSingleton<Parrot.Api.Realtime.RealtimeAudience>();
builder.Services.AddSingleton<Parrot.Api.Realtime.IRealtimeAudience>(sp => sp.GetRequiredService<Parrot.Api.Realtime.RealtimeAudience>());
builder.Services.AddSingleton<Parrot.Api.Realtime.AgentEventsRouter>();
builder.Services.AddHostedService<Parrot.Api.Realtime.AgentEventsConsumer>();
// Products & Services changes, from the catalog service's events, into the activity log.
builder.Services.AddHostedService<Parrot.Api.Realtime.CatalogActivityConsumer>();
// What agents do inside Omni-AI (refused tools, questions, hand-overs), from activity.events, into the activity log.
builder.Services.AddHostedService<Parrot.Api.Realtime.AgentActivityConsumer>();

// Controllers & OpenAPI
// The media endpoint is served cross-origin (the web app and API are on different domains).
// The signed URL is the credential — no cookies or auth headers — so AllowAnyOrigin is safe.
builder.Services.AddCors(options =>
{
    options.AddPolicy("Media", policy => policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
});

// Every signed-in request is checked against the person's access in the
// session's workspace; see WorkspaceAccessFilter.
builder.Services.AddControllers(options =>
{
    // A signed-out device's token stops working before it expires (SessionActiveFilter), then workspace access.
    options.Filters.Add<Parrot.Api.Security.SessionActiveFilter>();
    options.Filters.Add<Parrot.Api.Security.WorkspaceAccessFilter>();
}).ConfigureApiBehaviorOptions(options =>
{
    Func<Microsoft.AspNetCore.Mvc.ActionContext, Microsoft.AspNetCore.Mvc.IActionResult> defaultResponseFactory = options.InvalidModelStateResponseFactory;
    options.InvalidModelStateResponseFactory = context =>
    {
        // Covers every provider webhook: a payload that fails model binding is rejected with a 400
        // before the controller runs, so without this the reason is never recorded anywhere.
        if (context.HttpContext.Request.Path.StartsWithSegments("/api/webhooks", StringComparison.OrdinalIgnoreCase))
        {
            ILogger logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("WebhookValidation");
            var errors = context.ModelState
                .Where(entry => entry.Value?.Errors.Count > 0)
                .SelectMany(entry => entry.Value!.Errors.Select(error => new
                {
                    Field = entry.Key,
                    Reason = string.IsNullOrEmpty(error.ErrorMessage) ? error.Exception?.Message : error.ErrorMessage,
                }));
            logger.LogWarning("Webhook validation failed. Path={Path} CorrelationId={CorrelationId} Errors={Errors}",
                context.HttpContext.Request.Path.Value,
                context.HttpContext.Response.Headers["X-Correlation-ID"].ToString(),
                System.Text.Json.JsonSerializer.Serialize(errors));

            // WhatsApp: answered 200, because Meta would only resend the same broken
            // body. The hash and length identify the body; Webhooks__LogBodies=true
            // logs it in full against the same CorrelationId.
            if (HttpMethods.IsPost(context.HttpContext.Request.Method)
                && context.HttpContext.Request.Path.StartsWithSegments("/api/webhooks/whatsapp", StringComparison.OrdinalIgnoreCase))
            {
                string rawBody = context.HttpContext.Items["RawBody"] as string ?? string.Empty;
                logger.LogWarning(
                    "WhatsApp webhook quarantined: payload could not be parsed. CorrelationId={CorrelationId} BodyLength={BodyLength} BodySha256={BodySha256}",
                    context.HttpContext.Response.Headers["X-Correlation-ID"].ToString(),
                    rawBody.Length,
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rawBody))));
                MessageMetrics.Webhooks.Add(1, new KeyValuePair<string, object?>("result", "parse_error"));
                return new Microsoft.AspNetCore.Mvc.OkResult();
            }
        }
        return defaultResponseFactory(context);
    };
});
builder.Services.AddParrotOpenApi();

WebApplication app = builder.Build();
// Said once at start: without a Firebase key, notifications reach the bell but never a phone.
app.Logger.LogInformation("notifications.push Enabled={Enabled}", app.Services.GetRequiredService<Parrot.Application.Notifications.IPushSender>().Configured);

// Resolved eagerly so a platform missing its mapper fails the boot, not the first message of that kind.
app.Services.GetRequiredService<IMessageDocumentMapperFactory>();

if (!storageConfigured)
{
    app.Logger.LogError(
        "Storage:Bucket and Storage:PublicBaseUrl are not set. The API is starting without them, but image uploads will fail until they are.");
}

// SSO startup diagnostic — logs what is configured so live issues can be traced without guessing.
// ClientId is a public value (it appears in the OAuth URL the browser visits), so logging it is safe.
// ClientSecret is never logged; only whether it is present.
string? googleClientId = builder.Configuration["GoogleOAuth:ClientId"];
bool googleSecretSet = !string.IsNullOrWhiteSpace(builder.Configuration["GoogleOAuth:ClientSecret"]);
string frontendBaseUrl = builder.Configuration["FrontendSettings:BaseUrl"] ?? "(not set)";
string? fbAppId = builder.Configuration["FacebookOAuth:AppId"];
bool fbSecretSet = !string.IsNullOrWhiteSpace(builder.Configuration["FacebookOAuth:AppSecret"]);

// Whether Google Calendar can be connected, and if not why: the Tools page shows "Coming soon" either way, so this
// is where to look. The redirect is what must be in Google Cloud's Authorized redirect URIs. No secret is logged.
GoogleCalendarSettings googleCalendar = app.Services.GetRequiredService<IOptions<GoogleCalendarSettings>>().Value;
app.Logger.LogInformation(
    "tools.google_calendar Ready={Ready} Reason={Reason} RedirectUri={RedirectUri}",
    googleCalendar.IsConfigured,
    googleCalendar.Missing() ?? "ready",
    string.IsNullOrWhiteSpace(googleCalendar.WebBaseUrl) ? "(FrontendSettings:BaseUrl not set)" : googleCalendar.RedirectUri);
// Calendly: the redirect URI must be registered in the Calendly developer portal. No secret is logged.
CalendlySettings calendlyConfig = app.Services.GetRequiredService<IOptions<CalendlySettings>>().Value;
app.Logger.LogInformation(
    "tools.calendly Ready={Ready} Reason={Reason} RedirectUri={RedirectUri}",
    calendlyConfig.IsConfigured,
    calendlyConfig.Missing() ?? "ready",
    string.IsNullOrWhiteSpace(calendlyConfig.WebBaseUrl) ? "(FrontendSettings:BaseUrl not set)" : calendlyConfig.RedirectUri);
// Cal.com: the redirect URI must be one of the OAuth client's redirect URIs at Cal.com. No secret is logged.
CalComSettings calComConfig = app.Services.GetRequiredService<IOptions<CalComSettings>>().Value;
app.Logger.LogInformation(
    "tools.cal_com Ready={Ready} Reason={Reason} RedirectUri={RedirectUri}",
    calComConfig.IsConfigured,
    calComConfig.Missing() ?? "ready",
    string.IsNullOrWhiteSpace(calComConfig.WebBaseUrl) ? "(FrontendSettings:BaseUrl not set)" : calComConfig.RedirectUri);

bool googlePlaceholder = string.IsNullOrWhiteSpace(googleClientId)
    || googleClientId.Contains("your-google", StringComparison.OrdinalIgnoreCase);

app.Logger.LogInformation(
    "SSO config — Google: ClientId={GoogleClientId} SecretSet={GoogleSecretSet} | Facebook: AppId={FacebookAppId} SecretSet={FacebookSecretSet} | FrontendBaseUrl={FrontendBaseUrl}",
    googleClientId ?? "(not set)",
    googleSecretSet,
    string.IsNullOrWhiteSpace(fbAppId) ? "(not set)" : fbAppId,
    fbSecretSet,
    frontendBaseUrl);

if (googlePlaceholder || !googleSecretSet)
{
    app.Logger.LogWarning(
        "SSO — Google sign-in will fail: {Reason}",
        googlePlaceholder ? "ClientId is missing or still the placeholder value" : "ClientSecret is not set");
}

if (!string.IsNullOrWhiteSpace(fbAppId) && !fbSecretSet)
{
    app.Logger.LogWarning("SSO — Facebook AppId is set but AppSecret is missing; Facebook sign-in will not be registered.");
}

if (builder.Configuration.GetValue<bool>("Database:ApplyMigrations"))
{
    using IServiceScope scope = app.Services.CreateScope();
    ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.Migrate();
}

// Every flag gets its row (email verification on), so it can be flipped in the database. Rows already there are left alone.
using (IServiceScope scope = app.Services.CreateScope())
{
    await Parrot.Infrastructure.FeatureFlags.FeatureFlagSeeder.SeedAsync(
        scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), app.Logger);
}

// Off means anyone can create a working account without proving they own the
// address: right for a deployment with no working mail, wrong for production.
if (!builder.Configuration.GetValue("FeatureFlags:" + FeatureFlagKeys.RequireEmailVerification, true))
{
    app.Logger.LogWarning(
        "Email verification at sign-up is OFF by configuration. A FeatureFlags row with Key '{Key}' overrides this without a deploy.",
        FeatureFlagKeys.RequireEmailVerification);
}

// Restores the client address and scheme before anything downstream reads them.
app.UseForwardedHeaders();

// Outermost after that, so it records the status the client actually got:
// handled exceptions as 500s, rate-limited calls as 429s.
app.UseMiddleware<MonitoringMiddleware>();

// Global Exception Handler (must be first in pipeline)
app.UseGlobalExceptionHandler();

// Request context: populates IRequestContext and opens the structured log scope
app.UseRequestContext();

// Capture raw body for webhook HMAC signature validation
app.UseRawBodyCapture();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();

    // A browsable view of the same document, at /swagger.
    app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Parrot API v1"));
}

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseHttpsRedirection();

// CORS before auth so preflight requests (OPTIONS) are answered without a token.
app.UseCors();

// After authentication, so a policy can count per account (TeamInvite does);
// before authorization, so a refused request is still counted, as before.
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();

// Only the agent's service token (agent:service, naming the workspace) opens the tools.
app.MapAgentTools();
app.MapPrometheusScrapingEndpoint("/metrics");

// The meter provider must exist first: measurements made before it are dropped.
app.Services.GetRequiredService<MeterProvider>();
MessageMetrics.StartAtZero();
app.MapHub<Parrot.Api.Realtime.MessagingHub>(Parrot.Api.Realtime.MessagingHub.Path);
app.MapDevelopmentRealtimeStub();

// ASP.NET buffers IFormFile uploads larger than 64 KB to /tmp/aspnetcoreTempXXXXXX files.
// These are normally deleted on request completion, but are orphaned when the process crashes
// under upload load. This cleans up any files left behind by a previous run.
string tempPath = Path.GetTempPath();
foreach (string staleTemp in Directory.EnumerateFiles(tempPath, "aspnetcoreTemp*"))
{
    try
    {
        if (File.GetLastWriteTimeUtc(staleTemp) < DateTime.UtcNow.AddMinutes(-5))
            File.Delete(staleTemp);
    }
    catch { /* best effort */ }
}

app.Run();
