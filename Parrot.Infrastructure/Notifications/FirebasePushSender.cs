using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Parrot.Application.Notifications;
using Parrot.Web.Features.Notifications;

namespace Parrot.Infrastructure.Notifications;

/// <summary>Where the Firebase service account (the server key that sends push) is found.</summary>
public sealed class FirebaseSettings
{
    public const string SectionName = "Firebase";

    /// <summary>The key's name in .env / .env.prod, read as it is when the file is passed straight to the container.</summary>
    public const string EnvName = "FIREBASE_SERVICE_ACCOUNT_JSON";

    /// <summary>Or the key file's path under its .env.prod name: the file must be mounted into the container there.</summary>
    public const string FileEnvName = "FIREBASE_SERVICE_ACCOUNT_FILE";

    /// <summary>The service account's JSON itself (FIREBASE_SERVICE_ACCOUNT_JSON on the server). A secret: never in the repo.</summary>
    public string? ServiceAccountJson { get; set; }

    /// <summary>Or a path to that JSON file.</summary>
    public string? ServiceAccountPath { get; set; }

    public static string? ReadJson(IConfiguration configuration)
    {
        FirebaseSettings settings = configuration.GetSection(SectionName).Get<FirebaseSettings>() ?? new();
        if (!string.IsNullOrWhiteSpace(settings.ServiceAccountJson)) return settings.ServiceAccountJson;
        // The production server hands .env.prod to the container as it is (env_file), so the key arrives under its
        // .env name. Some env-file readers keep the single quotes around it: those aren't part of the JSON.
        if (Unquote(configuration[EnvName]) is { } raw) return raw;
        string? path = Unquote(settings.ServiceAccountPath) ?? Unquote(configuration[FileEnvName]);
        if (path is null || !File.Exists(path)) return null;
        // Compose mounts /dev/null there when no key file is set: empty means push is off, not a broken key.
        string json = File.ReadAllText(path);
        return string.IsNullOrWhiteSpace(json) ? null : json;
    }

    private static string? Unquote(string? value)
    {
        string trimmed = value?.Trim() ?? "";
        if (trimmed.Length > 1 && trimmed[0] is '\'' or '"' && trimmed[^1] == trimmed[0]) trimmed = trimmed[1..^1].Trim();
        return trimmed.Length > 0 ? trimmed : null;
    }
}

/// <summary>
/// Sends push through Firebase Cloud Messaging as data-only messages, so the phone shows each one itself, on its
/// channel and stacked by group (<see cref="NotificationPush.Read"/>). High priority, so it shows while the phone sleeps.
/// </summary>
public sealed class FirebasePushSender : IPushSender
{
    /// <summary>The most Firebase takes in one send.</summary>
    private const int Batch = 500;

    /// <summary>A push older than this isn't worth showing: it's in the bell.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    private readonly FirebaseMessaging messaging;
    private readonly ILogger<FirebasePushSender> logger;

    public FirebasePushSender(string serviceAccountJson, ILogger<FirebasePushSender> logger)
    {
        this.logger = logger;
#pragma warning disable CS0618 // FromJson: the key is the server's own, from its configuration, not user input.
        GoogleCredential credential = GoogleCredential.FromJson(serviceAccountJson);
#pragma warning restore CS0618
        FirebaseApp app = FirebaseApp.GetInstance("yara-push") ?? FirebaseApp.Create(new AppOptions { Credential = credential }, "yara-push");
        messaging = FirebaseMessaging.GetMessaging(app);
    }

    public bool Configured => true;

    public async Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<string> tokens, PushPayload push, CancellationToken ct = default)
    {
        Dictionary<string, string> data = NotificationPush.Data(push);
        List<string> dead = [];
        foreach (string[] chunk in tokens.Distinct(StringComparer.Ordinal).Chunk(Batch))
        {
            List<Message> messages = chunk.Select(token => new Message
            {
                Token = token,
                Data = data,
                Android = new AndroidConfig { Priority = Priority.High, TimeToLive = Lifetime },
            }).ToList();
            BatchResponse response = await messaging.SendEachAsync(messages, ct);
            for (int i = 0; i < response.Responses.Count; i++)
            {
                if (response.Responses[i] is { IsSuccess: false, Exception: { } error })
                {
                    // Unregistered: the app was removed or its data cleared. SenderIdMismatch: a token from another
                    // Firebase project. Neither will ever work again; anything else might next time.
                    if (error.MessagingErrorCode is MessagingErrorCode.Unregistered or MessagingErrorCode.SenderIdMismatch) dead.Add(chunk[i]);
                    else logger.LogWarning("notifications.push_not_sent Code={Code}", error.MessagingErrorCode?.ToString() ?? error.ErrorCode.ToString());
                }
            }
        }

        return dead;
    }
}
