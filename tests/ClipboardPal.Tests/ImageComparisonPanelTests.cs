using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Drives the card, palette and Enter routes through real PNG decoding without invoking clipboard actions.</summary>
    [Theory]
    [InlineData("keyboard", false)]
    [InlineData("palette", true)]
    [InlineData("pointer", false)]
    public async Task ImageComparisonRespectsMarkOrderAndLivePrivacy(string route, bool withOcr)
    {
        using var cards = new ComparisonCards(withOcr);
        await WithPanelAsync(cards.Items, async (window, model, settings, platform, token) =>
        {
            foreach (var index in new[] { 1, 0 })
            {
                if (route == "pointer")
                {
                    var card = CardAt(window, index);
                    var point = card.TranslatePoint(new Point(3, card.Bounds.Height / 2), window)!.Value;
                    window.MouseDown(point, MouseButton.Left, RawInputModifiers.Meta);
                    window.MouseUp(point, MouseButton.Left, RawInputModifiers.Meta);
                }
                else
                {
                    model.SelectItem(model.FilteredItems[index]);
                    Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
                }
                Assert.True(model.FilteredItems[index].IsMarked);
            }

            var action = window.GetControl<Button>("TextToolsButton");
            Assert.Equal(model.Loc["imageCompare.start"], AutomationProperties.GetName(action));
            if (route == "palette")
            {
                Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Meta);
                await SettleLayoutAsync(window);
                window.KeyTextInput(model.Loc["imageCompare.start"]);
                Assert.Single(window.GetControl<ListBox>("PaletteResults").Items);
            }
            if (route == "pointer")
            {
                await SettleLayoutAsync(window);
                var center = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
            }
            else
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            var editor = Assert.IsType<ImageComparisonWindow>(window.ComparisonWindow);
            Assert.False(window.IsPanelOnScreen);
            Assert.DoesNotContain(model.Items, item => item.IsMarked);
            Assert.Equal(model.Loc["tools.title"], AutomationProperties.GetName(action));
            if (route != "pointer")
            {
                editor.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Assert.True(editor.IsVisible);
                editor.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            }

            await editor.Loading.WaitAsync(token);
            var first = editor.GetControl<Image>("FirstImage");
            var second = editor.GetControl<Image>("SecondImage");
            Assert.Equal(17, first.Source!.Size.Width);
            Assert.Equal(16, second.Source!.Size.Width);
            Assert.Equal(model.Loc["imageCompare.differentSize"], editor.GetControl<TextBlock>("Status").Text);
            window.ShowPanel();
            Assert.Same(editor, window.ComparisonWindow);
            Assert.False(window.IsPanelOnScreen);
            if (route == "palette")
            {
                model.Items.RemoveAt(1);
            }
            else
            {
                settings.ExcludedApps = "SyntheticCapture";
                Assert.NotNull(first.Source);
                settings.HideExcludedAppHistory = true;
            }
            Assert.Null(first.Source);
            Assert.Null(second.Source);
            Assert.Equal(model.Loc["imageCompare.unavailable"], editor.GetControl<TextBlock>("Status").Text);
            editor.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            await window.PendingComparison.WaitAsync(token);
            Assert.Null(window.ComparisonWindow);
            Assert.False(window.IsPanelOnScreen);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });
    }

    /// <summary>Leaving one image unrecognized must never silently omit it or paste a different selected card.</summary>
    [Fact]
    public async Task ImageComparisonRejectsIncompleteAndMixedTextSelections()
    {
        using var cards = new ComparisonCards(withOcr: false);
        await WithPanelAsync(cards.Items, (window, model, _, platform, _) =>
        {
            model.SelectItem(model.FilteredItems[0]);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(model.Loc["imageCompare.needPair"], model.ToastMessage);
            model.SelectItem(model.FilteredItems[2]);
            Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(model.Loc["imageCompare.mixed"], model.ToastMessage);
            Assert.True(window.IsPanelOnScreen);
            Assert.True(model.FilteredItems[0].IsMarked);
            Assert.True(model.FilteredItems[2].IsMarked);
            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.True(window.IsPanelOnScreen);
            Assert.Null(window.ComparisonWindow);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            return Task.CompletedTask;
        });
    }

    /// <summary>Closing the comparison cancels decoding, immediately permits text tools and keeps shutdown joined to late work.</summary>
    [Theory]
    [InlineData(Key.D, PhysicalKey.D)]
    [InlineData(Key.E, PhysicalKey.E)]
    public async Task ImageComparisonClosingReleasesTextRoutesWhileDraining(Key key, PhysicalKey physicalKey)
    {
        using var cards = new ComparisonCards(withOcr: true);
        var delayed = new TaskCompletionSource<ImageComparisonOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken request = default;
        await WithPanelAsync(cards.Items, async (window, model, _, platform, token) =>
        {
            MarkPair();
            Press(window, Key.Enter, PhysicalKey.Enter);
            var editor = Assert.IsType<ImageComparisonWindow>(window.ComparisonWindow);
            Assert.True(request.CanBeCanceled);
            editor.Close();
            Assert.True(request.IsCancellationRequested);
            await SettleLayoutAsync(window);
            Assert.False(window.PendingComparison.IsCompleted);
            window.ShowPanel();
            await SettleLayoutAsync(window);
            MarkPair();
            Window? opened = null;
            using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((current, _) => opened = current);
            try
            {
                Press(window, key, physicalKey, RawInputModifiers.Meta);
                Assert.IsType(key == Key.D ? typeof(TextComparisonWindow) : typeof(TextToolsWindow), opened);
            }
            finally
            {
                opened?.Close();
                delayed.TrySetCanceled(request);
            }
            await window.StopClipActionsAsync().WaitAsync(token);
            Assert.True(window.PendingComparison.IsCompletedSuccessfully);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);

            /// <summary>Marks the saved images in their displayed order in each fresh panel session.</summary>
            void MarkPair()
            {
                foreach (var item in model.FilteredItems.Take(2))
                {
                    model.SelectItem(item);
                    Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
                }
            }
        }, loadComparison: (_, _, token) =>
        {
            request = token;
            return delayed.Task;
        });
    }

    /// <summary>Simulates bounded native work that returns after shutdown has started.</summary>
    [Fact]
    public async Task ImageComparisonShutdownJoinsTheOutstandingDecode()
    {
        using var cards = new ComparisonCards(withOcr: false);
        var delayed = new TaskCompletionSource<ImageComparisonOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken request = default;
        await WithPanelAsync(cards.Items, async (window, model, _, platform, token) =>
        {
            foreach (var item in model.FilteredItems.Take(2))
            {
                model.SelectItem(item);
                Press(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            }
            Press(window, Key.Enter, PhysicalKey.Enter);
            var editor = Assert.IsType<ImageComparisonWindow>(window.ComparisonWindow);
            var stop = window.StopClipActionsAsync();
            Assert.False(editor.IsVisible);
            Assert.True(request.IsCancellationRequested);
            Assert.False(stop.IsCompleted);
            delayed.SetException(new IOException("Synthetic delayed failure"));
            await stop.WaitAsync(token);
            Assert.Null(window.ComparisonWindow);
            window.ShowPanel();
            Assert.False(window.IsPanelOnScreen);
            Assert.Equal(0, platform.PasteCount);
        }, loadComparison: (_, _, token) =>
        {
            request = token;
            return delayed.Task;
        });
    }

    /// <summary>Provides two different-width pictures and a text card in the isolated test profile.</summary>
    private sealed class ComparisonCards : IDisposable
    {
        internal ClipItem[] Items { get; } = SampleCards(3);

        /// <summary>Writes unique PNG files that survive the normal history availability check.</summary>
        internal ComparisonCards(bool withOcr)
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            var history = new HistoryStore();
            for (var index = 0; index < 2; index++)
            {
                var clip = Items[index];
                clip.Type = ClipItemType.Image;
                clip.Text = null;
                clip.OcrText = withOcr ? $"recognized {index}" : null;
                clip.SourceApp = "SyntheticCapture";
                clip.ImagePath = history.NewImagePath();
                using var pixels = new SKBitmap(16 + index, 12);
                pixels.Erase(SKColors.Navy);
                using var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(clip.ImagePath, encoded.ToArray());
            }
        }

        /// <summary>Deletes only files created by this scenario.</summary>
        public void Dispose()
        {
            File.Delete(Items[0].ImagePath!);
            File.Delete(Items[1].ImagePath!);
        }
    }
}
