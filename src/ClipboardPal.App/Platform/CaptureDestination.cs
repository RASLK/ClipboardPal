using Avalonia.Platform.Storage;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>Publishes a complete export without overwriting an unrelated screenshot or a previous good file.</summary>
internal static class CaptureDestination
{
    /// <summary>Chooses a collision-resistant file name even for simultaneous saves.</summary>
    internal static string FileName(string extension) =>
        $"ClipboardPal-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..6]}.{extension}";

    /// <summary>Creates a private seekable scratch file removed automatically when the recording is closed.</summary>
    internal static FileStream OpenRecording() =>
        OpenNew(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), temporary: true);

    /// <summary>Uses owner-only permissions on Unix for both staged exports and temporary recordings.</summary>
    private static FileStream OpenNew(string path, bool temporary)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Share = FileShare.None,
            Access = FileAccess.ReadWrite,
            Options = FileOptions.Asynchronous | (temporary ? FileOptions.DeleteOnClose : FileOptions.None)
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return new FileStream(path, options);
    }

    /// <summary>Ask for a local folder only on first use and remember it after a successful write.</summary>
    internal static async Task<bool> SaveToPreferredFolderAsync(AppSettings settings, string folder, string extension,
        Stream source, Func<Task<string?>> chooseFolder, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var firstSave = string.IsNullOrWhiteSpace(folder);
        var target = firstSave ? await chooseFolder() : folder;
        if (target is null)
        {
            return false;
        }
        await Task.Run(() => SaveInFolderAsync(target, extension, source, token), token);
        // Keep any newer preference set while the picker was open.
        if (firstSave && !settings.AskWhereToSave && string.IsNullOrWhiteSpace(settings.ScreenshotFolder))
        {
            settings.ScreenshotFolder = target;
        }
        return true;
    }

    /// <summary>Never resolves a missing or relative user preference against the application's working directory.</summary>
    internal static Task SaveInFolderAsync(string folder, string extension, Stream source, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException("The selected export folder is unavailable.");
        }
        return WriteLocalAsync(Path.Combine(folder, FileName(extension)), source, false, token);
    }

    /// <summary>Release the owner immediately when a native picker outlives the window that opened it.</summary>
    internal static async Task<T?> AwaitPickerAsync<T>(Task<T?> picker, CancellationToken token)
        where T : class, IStorageItem
    {
        try
        {
            return await picker.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = ReleaseLateSelectionAsync(picker);
            return null;
        }
    }

    /// <summary>Dispose an abandoned selection on the UI thread without keeping its owner alive.</summary>
    private static async Task ReleaseLateSelectionAsync<T>(Task<T?> picker) where T : class, IStorageItem
    {
        try
        {
            (await picker)?.Dispose();
        }
        catch (Exception)
        {
            // The abandoned dialog cannot affect the cancelled export.
        }
    }

    /// <summary>Honors the native picker's overwrite decision and rejects a misleading filename extension.</summary>
    internal static async Task SavePickedAsync(IStorageFile file, string extension, Stream source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!HasExtension(file.Name, extension))
        {
            throw new InvalidDataException("File extension does not match the requested format.");
        }

        if (file.TryGetLocalPath() is { } path)
        {
            await WriteLocalAsync(path, source, true, token).ConfigureAwait(false);
            return;
        }

        // Stream-only providers have no atomic replacement primitive. Never truncate an existing
        // or unverified document. Native pickers normally return a new empty document here.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var properties = await file.GetBasicPropertiesAsync().WaitAsync(deadline.Token).ConfigureAwait(false);
        if (properties.Size != 0)
        {
            throw new IOException("Choose a new file for this storage provider.");
        }

        await using var target = await OpenProviderAsync(file.OpenWriteAsync(), deadline.Token).ConfigureAwait(false);
        await ReplaceContentsAsync(target, source, deadline.Token).ConfigureAwait(false);
    }

    /// <summary>Stops waiting for a stalled portal and takes responsibility for a late stream.</summary>
    internal static async Task<Stream> OpenProviderAsync(Task<Stream> opening, CancellationToken token)
    {
        try
        {
            return await opening.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _ = DisposeLateStreamAsync(opening);
            throw;
        }
    }

    /// <summary>Releases a stream opened by a cancelled, non-cancellable native file request.</summary>
    private static async Task DisposeLateStreamAsync(Task<Stream> opening)
    {
        try
        {
            await using var stream = await opening.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller already observed cancellation and will not use this document.
        }
    }

    /// <summary>Both .jpg and .jpeg are common results of a JPEG save dialog.</summary>
    internal static bool HasExtension(string name, string extension) =>
        Path.GetExtension(name).Equals("." + extension, StringComparison.OrdinalIgnoreCase) ||
        (extension is "jpg" or "jpeg" && Path.GetExtension(name).Equals(
            extension == "jpg" ? ".jpeg" : ".jpg", StringComparison.OrdinalIgnoreCase));

    /// <summary>Stages on the destination volume. Only an explicit picker selection permits overwriting.</summary>
    internal static async Task WriteLocalAsync(string path, Stream source, bool overwrite, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var staging = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetRandomFileName());
        var output = OpenNew(staging, temporary: false);
        try
        {
            await using (output)
            {
                await ReplaceContentsAsync(output, source, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, path, overwrite);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    /// <summary>Truncates stale bytes when the storage provider opens an existing longer file.</summary>
    internal static async Task ReplaceContentsAsync(Stream output, Stream source, CancellationToken token)
    {
        if (output.CanSeek)
        {
            output.Position = 0;
        }
        await source.CopyToAsync(output, token).ConfigureAwait(false);
        if (output.CanSeek)
        {
            output.SetLength(output.Position);
        }
        await output.FlushAsync(token).ConfigureAwait(false);
    }
}
