using System.Text;

namespace Parrot.SharedComponents.Features.Inbox;

public enum InboxFileSource { Photos, Files, Camera }
public sealed record InboxMediaAttachment(string Id, string Name, string ContentType, long SizeBytes, string? Url, string State = "ready", int? VoiceSeconds = null)
{
    public bool IsImage => ContentType is "image/jpeg" or "image/png" or "image/webp" or "image/gif";
    public bool CanPreview => IsImage && State == "ready" && SafeUrl(Url);
    // Any audio in a chat plays in place, as messaging apps do (designer, 7 December 2026): a customer's WhatsApp note
    // comes as audio/ogg without a length, which the player reads from the audio itself.
    public bool IsVoice => ContentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase);
    public bool CanPlay => IsVoice && State == "ready" && (SafeUrl(Url) || Url?.StartsWith($"data:{ContentType};base64,", StringComparison.Ordinal) == true);
    public static bool SafeUrl(string? url) => !string.IsNullOrWhiteSpace(url) &&
        (url.StartsWith("data:image/png;base64,", StringComparison.Ordinal) || url.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) ||
         Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo));
}

/// <summary>Owns one bounded selection. Raw bytes stay out of page markup and logs.</summary>
public sealed class InboxPendingAttachment(string name, string contentType, byte[] content, int? voiceSeconds = null)
{
    public Guid SelectionId { get; } = Guid.NewGuid();
    public string Name { get; } = Path.GetFileName(name.Replace('\\', '/'));
    public string ContentType { get; } = contentType;
    public ReadOnlyMemory<byte> Content { get; } = content;
    public bool IsImage => ContentType is "image/jpeg" or "image/png";
    public int? VoiceSeconds { get; } = voiceSeconds;
    public bool IsVoice => VoiceSeconds is > 0 && ContentType is "audio/mp4" or "audio/webm";
    private string? _preview;
    public string? Preview => IsImage ? _preview ??= $"data:{ContentType};base64,{Convert.ToBase64String(Content.Span)}" : null;
    public string? VoicePreview => IsVoice ? _preview ??= $"data:{ContentType};base64,{Convert.ToBase64String(Content.Span)}" : null;
}
public sealed record InboxFileReply(Guid RequestId, string? Caption, InboxPendingAttachment File)
{
    public string? ReplyToMessageId { get; init; }
}
public sealed record InboxFileContent(string Name, string ContentType, ReadOnlyMemory<byte> Content);

/// <summary>Separate capability boundary; no real mobile API adapter is registered yet.</summary>
public interface IInboxMediaData
{
    Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxFileReply reply, CancellationToken token);
    Task<InboxFileContent> DownloadAsync(string workspace, InboxConversationKey key, string attachmentId, CancellationToken token);
}
public sealed class UnavailableInboxMediaData : IInboxMediaData
{
    public Task<InboxChatMessage> SendAsync(string workspace, InboxConversationKey key, InboxFileReply reply, CancellationToken token) => throw new InvalidOperationException("File sending is not connected on this device yet.");
    public Task<InboxFileContent> DownloadAsync(string workspace, InboxConversationKey key, string attachmentId, CancellationToken token) => throw new InvalidOperationException("File access is not connected on this device yet.");
}

/// <summary>Host-owned system picker/keyboard/export, not an API or demo data store.</summary>
public interface IInboxAttachmentDevice
{
    bool UsesNativePicker { get; }
    Task<InboxPendingAttachment?> PickAsync(InboxFileSource source, CancellationToken token);
    /// <summary>Photos can be picked several at once (up to <paramref name="limit"/>); other sources give one.</summary>
    async Task<IReadOnlyList<InboxPendingAttachment>> PickManyAsync(InboxFileSource source, int limit, CancellationToken token) =>
        await PickAsync(source, token) is { } one ? [one] : [];
    Task HideKeyboardAsync();
    // Confirms the platform export UI opened, never that a file was saved elsewhere.
    Task ExportAsync(InboxFileContent file, CancellationToken token);
}

public static class InboxAttachmentRules
{
    public const long MaxImageBytes = 5 * 1024 * 1024;
    public const long MaxFileBytes = 16 * 1024 * 1024;
    public const int MaxCaptionLength = 1024;
    public const string Accept = ".jpg,.jpeg,.png,.pdf,.txt,.doc,.docx,.xls,.xlsx,.ppt,.pptx";
    public static string? ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".pdf" => "application/pdf", ".txt" => "text/plain",
        ".doc" => "application/msword", ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel", ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".ppt" => "application/vnd.ms-powerpoint", ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation", _ => null
    };
    public static string? Validate(string name, long size) => ContentType(name) is not { } type ? "Choose a JPEG or PNG photo, PDF, Office document or text file."
        : size <= 0 ? "That file is empty. Choose another file."
        : type.StartsWith("image/", StringComparison.Ordinal) && size > MaxImageBytes ? "Photos can be up to 5 MB. Choose a smaller photo."
        : size > MaxFileBytes ? "Files can be up to 16 MB. Choose a smaller file." : null;
    public static string? Validate(InboxPendingAttachment file)
    {
        if (file.VoiceSeconds is not null) return InboxVoiceRules.Validate(file);
        if (Validate(file.Name, file.Content.Length) is { } error) return error;
        if (file.ContentType != ContentType(file.Name)) return "That file’s type does not match its name.";
        var bytes = file.Content.Span;
        bool starts(params byte[] prefix) => file.Content.Span.StartsWith(prefix);
        var valid = file.ContentType switch {
            "image/png" => starts(137, 80, 78, 71, 13, 10, 26, 10), "image/jpeg" => starts(255, 216, 255),
            "application/pdf" => starts(37, 80, 68, 70, 45), "text/plain" => !bytes.Contains((byte)0),
            _ when file.Name.EndsWith("x", StringComparison.OrdinalIgnoreCase) => starts(80, 75, 3, 4),
            _ => starts(208, 207, 17, 224, 161, 177, 26, 225)
        };
        return valid ? null : "That file could not be recognised. Choose another file.";
    }
    public static async Task<InboxPendingAttachment> ReadAsync(string name, Stream stream, CancellationToken token)
    {
        var type = ContentType(name) ?? throw new InvalidOperationException("Choose a JPEG or PNG photo, PDF, Office document or text file.");
        var limit = type.StartsWith("image/", StringComparison.Ordinal) ? MaxImageBytes : MaxFileBytes;
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token);
            if (read == 0) break;
            if (output.Length + read > limit) throw new InvalidOperationException(type.StartsWith("image/", StringComparison.Ordinal) ? "Photos can be up to 5 MB." : "Files can be up to 16 MB.");
            await output.WriteAsync(buffer.AsMemory(0, read), token);
        }
        var file = new InboxPendingAttachment(name, type, output.ToArray());
        if (Validate(file) is { } error) throw new InvalidOperationException(error);
        return file;
    }
}
