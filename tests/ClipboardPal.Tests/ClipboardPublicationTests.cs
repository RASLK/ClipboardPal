using Avalonia.Input;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class ClipboardPublicationTests
{
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGMQMgn7DwAClAGcHVtGXwAAAABJRU5ErkJggg==";

    /// <summary>
    /// Checks that a manager that never acknowledges can leave the text selection locally readable
    /// </summary>
    [Fact]
    public async Task SilentX11ManagerDoesNotBlockTextWeAlreadyOwn()
    {
        var manager = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clipboard = new X11Clipboard(manager.Task);

        await X11ClipboardPublication.PublishTextAsync("synthetic OCR", clipboard.SetDataAsync,
                clipboard.TryGetInProcessDataAsync, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(manager.Task.IsCompleted);
        Assert.Equal("synthetic OCR", await clipboard.OwnedTransfer!.TryGetTextAsync());
        manager.SetResult();
    }

    /// <summary>
    /// Requires publication to fail when the clipboard service never acquires the selection
    /// </summary>
    [Fact]
    public async Task PendingX11ManagerDoesNotHideFailureToAcquireSelection()
    {
        var manager = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clipboard = new X11Clipboard(manager.Task) { BecomesOwner = false };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            X11ClipboardPublication.PublishTextAsync("synthetic OCR", clipboard.SetDataAsync,
                    clipboard.TryGetInProcessDataAsync, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2)));

        manager.SetResult();
    }

    /// <summary>Immediate completion still requires ownership, including when no manager is present.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletedX11WriteChecksSelectionOwnership(bool owns)
    {
        var clipboard = new X11Clipboard(Task.CompletedTask) { BecomesOwner = owns };
        var pending = X11ClipboardPublication.PublishTextAsync("synthetic OCR", clipboard.SetDataAsync,
            clipboard.TryGetInProcessDataAsync, CancellationToken.None);
        if (owns)
        {
            await pending;
            Assert.Equal("synthetic OCR", await clipboard.OwnedTransfer!.TryGetTextAsync());
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        }
    }

    /// <summary>
    /// Checks that a pre-canceled operation leaves the fake selection untouched
    /// </summary>
    [Fact]
    public async Task CancelledX11TextDoesNotReplaceSelection()
    {
        var clipboard = new X11Clipboard(Task.CompletedTask);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            X11ClipboardPublication.PublishTextAsync("synthetic OCR", clipboard.SetDataAsync,
                clipboard.TryGetInProcessDataAsync, new CancellationToken(true)));

        Assert.Null(clipboard.OwnedTransfer);
    }

    /// <summary>
    /// Checks that PNG publication exposes the original bytes with the standard image/png format
    /// </summary>
    [Fact]
    public async Task X11PngPublishesExactStandardMimePayloadWithoutAReadback()
    {
        var clipboard = new X11Clipboard(Task.CompletedTask);
        var png = Convert.FromBase64String(OnePixelPng);

        var transfer = await X11ClipboardPublication.PublishPngAsync(png, clipboard.SetDataAsync,
            clipboard.TryGetInProcessDataAsync);

        Assert.Same(clipboard.OwnedTransfer, transfer);
        var format = Assert.IsType<DataFormat<byte[]>>(Assert.Single(transfer.Formats));
        Assert.Equal(DataFormat.CreateBytesPlatformFormat("image/png"), format);
        Assert.Equal(png, await transfer.TryGetValueAsync(format));
    }

    /// <summary>A PNG selection must be checked immediately even when the optional manager ignores SAVE_TARGETS.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SilentX11ManagerCannotBlockOrFakePngOwnership(bool owns)
    {
        var manager = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var clipboard = new X11Clipboard(manager.Task) { BecomesOwner = owns };
        var published = X11ClipboardPublication.PublishPngAsync(Convert.FromBase64String(OnePixelPng),
            clipboard.SetDataAsync, clipboard.TryGetInProcessDataAsync).WaitAsync(TimeSpan.FromSeconds(2));
        if (owns)
        {
            Assert.Same(clipboard.OwnedTransfer, await published);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => published);
        }
        Assert.False(manager.Task.IsCompleted);
        manager.SetException(new IOException("Late synthetic failure."));
    }

    /// <summary>Preserves a synchronous backend rejection even if previous data still appears readable.</summary>
    [Fact]
    public async Task ImmediateX11BackendErrorIsNotReportedAsOwnership()
    {
        var clipboard = new X11Clipboard(Task.FromException(new IOException("Synthetic failure.")));
        await Assert.ThrowsAsync<IOException>(() => X11ClipboardPublication.PublishPngAsync(
            Convert.FromBase64String(OnePixelPng), clipboard.SetDataAsync, clipboard.TryGetInProcessDataAsync));
    }

    /// <summary>
    /// Models selection ownership independently of when the clipboard manager acknowledges a save
    /// </summary>
    /// <param name="save">Task representing the clipboard manager's save</param>
    private sealed class X11Clipboard(Task save)
    {
        public bool BecomesOwner { get; init; } = true;
        public IAsyncDataTransfer? OwnedTransfer { get; private set; }

        /// <summary>
        /// Acquires the transfer when enabled and returns the manager save task
        /// </summary>
        /// <param name="dataTransfer">Formats supplied by clipboard publication</param>
        public Task SetDataAsync(IAsyncDataTransfer dataTransfer)
        {
            if (BecomesOwner)
            {
                OwnedTransfer = dataTransfer;
            }
            return save;
        }

        /// <summary>
        /// Returns the transfer held by this simulated clipboard owner
        /// </summary>
        public Task<IAsyncDataTransfer?> TryGetInProcessDataAsync() => Task.FromResult(OwnedTransfer);
    }
}
