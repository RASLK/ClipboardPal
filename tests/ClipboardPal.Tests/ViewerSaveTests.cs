using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Platform.Storage;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ViewerSaveTests
{
    /// <summary>Exercise the history viewer with a synthetic image and real files in a private folder.</summary>
    [Fact]
    public async Task OnlyCommittedPicturesShowTheThemedSuccessEffect()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            Assert.IsAssignableFrom<App>(Application.Current).ApplyTheme(ThemeKind.NewYear);
            var folder = Directory.CreateTempSubdirectory("clipboardpal-viewer-");
            var source = Path.Combine(folder.FullName, "source.png");
            var target = Path.Combine(folder.FullName, "export.png");
            var invalid = Path.Combine(folder.FullName, "export.jpg");
            try
            {
                using var bitmap = new SKBitmap(8, 8);
                bitmap.Erase(SKColors.CornflowerBlue);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(source, data.ToArray());
                File.WriteAllBytes(invalid, [1, 2]);
                File.WriteAllBytes(target, [3, 4]);
                var localization = new LocalizationService();
                var result = new Feedback();
                var item = new ClipItem { Type = ClipItemType.Image, ImagePath = source };
                var viewer = new ImageViewerWindow(item, localization, _ => Task.CompletedTask, _ => Task.CompletedTask)
                {
                    SaveFeedback = result
                };
                viewer.Show();
                try
                {
                    var save = viewer.FindControl<Button>("SaveButton")!;
                    Assert.Equal(localization["viewer.save"], ControlAutomationPeer.CreatePeerForElement(save).GetName());
                    Assert.Equal(ThemeKind.NewYear, Assert.IsType<ThemeGlyph>(save.Content).Palette);
                    await viewer.SaveAsync(_ => Task.FromResult<IStorageFile?>(null));
                    Assert.Empty(result.Results);
                    await viewer.SaveAsync(_ => viewer.StorageProvider.TryGetFileFromPathAsync(invalid));
                    Assert.Equal((FeedbackKind.Failure, localization["screenshot.error.file"]), Assert.Single(result.Results));
                    Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(invalid));
                    result.Results.Clear();
                    await viewer.SaveAsync(_ => viewer.StorageProvider.TryGetFileFromPathAsync(target));
                    Assert.Equal((FeedbackKind.Success, localization["viewer.saved"]), Assert.Single(result.Results));
                    Assert.Equal(data.ToArray(), File.ReadAllBytes(target));
                    Assert.True(save.IsEnabled);

                    // Closing a viewer while the picker is open must not save a late selection.
                    result.Results.Clear();
                    var late = await viewer.StorageProvider.TryGetFileFromPathAsync(target);
                    Assert.NotNull(late);
                    var choice = new TaskCompletionSource<IStorageFile?>();
                    var pending = viewer.SaveAsync(_ => choice.Task);
                    Assert.False(save.IsEnabled);
                    viewer.Close();
                    await pending.WaitAsync(TimeSpan.FromSeconds(1));
                    File.WriteAllBytes(target, [5]);
                    choice.SetResult(late);
                    Assert.Equal(new byte[] { 5 }, File.ReadAllBytes(target));
                    Assert.Empty(result.Results);
                }
                finally
                {
                    if (viewer.IsVisible)
                    {
                        viewer.Close();
                    }
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
            return true;
        }, deadline.Token);
    }

    private sealed class Feedback : IFeedbackOverlay
    {
        internal List<(FeedbackKind, string?)> Results { get; } = [];

        /// <summary>Collect outcomes without drawing a real desktop overlay.</summary>
        public void Flash(FeedbackKind kind, ScreenPoint? anchor = null, string? caption = null) =>
            Results.Add((kind, caption));

        /// <summary>The viewer does not initiate screen capture.</summary>
        public IDisposable SuspendForCapture() => throw new NotSupportedException();

        /// <summary>The viewer only announces a final outcome.</summary>
        public IDisposable ShowWhileWaiting(ScreenPoint? anchor, string caption) => throw new NotSupportedException();
    }
}
