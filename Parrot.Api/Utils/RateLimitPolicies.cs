namespace Parrot.Api.Utils;

public static class RateLimitPolicies
{
    public const string Register = "auth:register";
    public const string Login = "auth:login";
    public const string VerifyEmail = "auth:verify-email";
    public const string ResendVerification = "auth:resend-verification";
    public const string ForgotPassword = "auth:forgot-password";
    public const string ResetPassword = "auth:reset-password";
    public const string ChangePassword = "auth:change-password";
    public const string TwoFactorSettings = "auth:two-factor-settings";
    public const string TwoFactorVerify = "auth:two-factor-verify";
    public const string TwoFactorResend = "auth:two-factor-resend";
    public const string Refresh = "auth:refresh";
    public const string WhatsAppWebhook = "webhooks:whatsapp";
    public const string FacebookWebhook = "webhooks:facebook";
    public const string TikTokWebhook = "webhooks:tiktok";
    public const string InstagramWebhook = "webhooks:instagram";
    public const string FileSend = "uploads:file-send";
    public const string ImageUpload = "uploads:image";
    public const string TeamInvite = "team:invite";
    public const string Checkout = "checkout";
    public const string AgentTest = "agents:test";
    public const string PushTest = "notifications:test";
}
