using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using Microsoft.Maui.Media;
using Microsoft.Maui.Storage;
using Microsoft.JSInterop;
using Parrot.SharedComponents.Features.Inbox;

namespace Parrot.Mobile.PlatformServices;

/// <summary>Only system-selected files are read. No gallery enumeration or upload.</summary>
public sealed class NativeInboxAttachmentDevice(IJSRuntime js) : IInboxAttachmentDevice
{
    public bool UsesNativePicker => true;
    public async Task<IReadOnlyList<InboxPendingAttachment>> PickManyAsync(InboxFileSource source, int limit, CancellationToken token)
    {
        if (source != InboxFileSource.Photos || limit <= 1) return await PickAsync(source, token) is { } one ? [one] : [];
        IEnumerable<FileResult?> selected;
        try
        {
            // The phone's own photo picker (no gallery permission): it shows the photos; the app receives only those picked.
            var options = new MediaPickerOptions { SelectionLimit = limit, MaximumWidth = 1600, MaximumHeight = 1600, CompressionQuality = 85, RotateImage = true, PreserveMetaData = false };
            selected = await MainThread.InvokeOnMainThreadAsync(() => MediaPicker.Default.PickPhotosAsync(options));
        }
        catch (PermissionException) { throw new InvalidOperationException("Photo access wasn’t allowed. You can choose a file instead, or allow access in your phone settings."); }
        catch (FeatureNotSupportedException) { throw new InvalidOperationException("This picker isn’t available on your device. Try Files instead."); }
        var files = new List<InboxPendingAttachment>();
        foreach (var photo in (selected ?? []).Where(item => item is not null).Take(limit))
        {
            token.ThrowIfCancellationRequested();
            await using var stream = await photo!.OpenReadAsync();
            files.Add(await InboxAttachmentRules.ReadAsync(photo.FileName, stream, token));
        }
        return files;
    }
    public async Task<InboxPendingAttachment?> PickAsync(InboxFileSource source, CancellationToken token)
    {
        FileResult? selected;
        try
        {
            var options = new MediaPickerOptions { SelectionLimit = 1, MaximumWidth = 1600, MaximumHeight = 1600, CompressionQuality = 85, RotateImage = true, PreserveMetaData = false };
            selected = source switch {
                InboxFileSource.Camera => await MainThread.InvokeOnMainThreadAsync(() => MediaPicker.Default.CapturePhotoAsync(options)),
                InboxFileSource.Photos => (await MainThread.InvokeOnMainThreadAsync(() => MediaPicker.Default.PickPhotosAsync(options))).FirstOrDefault(),
                _ => await MainThread.InvokeOnMainThreadAsync(() => FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose a file" }))
            };
        }
        catch (PermissionException) { throw new InvalidOperationException(source == InboxFileSource.Camera ? "Camera access wasn’t allowed. Allow it in your phone settings, or choose a photo instead." : "Photo access wasn’t allowed. You can choose a file instead, or allow access in your phone settings."); }
        catch (FeatureNotSupportedException) { throw new InvalidOperationException("This picker isn’t available on your device. Try Files instead."); }
        token.ThrowIfCancellationRequested();
        if (selected is null) return null;
        await using var stream = await selected.OpenReadAsync();
        return await InboxAttachmentRules.ReadAsync(selected.FileName, stream, token);
    }
    public async Task HideKeyboardAsync()
    {
        await using var module = await js.InvokeAsync<IJSObjectReference>("import", "./_content/Parrot.SharedComponents/js/mobile-inbox-media.js");
        await module.InvokeVoidAsync("blurField");
#if ANDROID
        await MainThread.InvokeOnMainThreadAsync(() => {
            var activity = Platform.CurrentActivity;
            var input = activity?.GetSystemService(Android.Content.Context.InputMethodService) as Android.Views.InputMethods.InputMethodManager;
            input?.HideSoftInputFromWindow(activity?.Window?.DecorView?.WindowToken, Android.Views.InputMethods.HideSoftInputFlags.None);
        });
#endif
    }
    public async Task ExportAsync(InboxFileContent file, CancellationToken token)
    {
        if (file.Content.Length > InboxAttachmentRules.MaxFileBytes) throw new InvalidOperationException("This file is too large to share.");
        token.ThrowIfCancellationRequested();
        var folder = Path.Combine(FileSystem.CacheDirectory, "inbox-exports", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var name = Path.GetFileName(file.Name.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = "attachment";
        var path = Path.Combine(folder, name);
        await File.WriteAllBytesAsync(path, file.Content.ToArray(), token);
        // Keep the file while another app consumes it; cache may be cleared by the OS.
        await MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareFileRequest { Title = "Save or share", File = new ShareFile(path, file.ContentType) }));
    }
}
