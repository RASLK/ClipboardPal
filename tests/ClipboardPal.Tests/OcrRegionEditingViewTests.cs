using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Edits full text before retry, preserves the original review draft and moves the correction with its region.</summary>
    [Fact]
    public Task OcrRegionEditingPreservesReadingOrderAndDraftBeforeCopy() =>
        WithRegionReviewAsync(false, UiLanguage.English, async (window, scenario, token) =>
        {
            const string note = "manual draft";
            var draft = window.GetControl<TextBox>("Editor");
            draft.Text = note;
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            var view = await PrepareRegionsAsync(window, token);
            var recognize = view.GetControl<Button>("RecognizeButton");
            var use = view.GetControl<Button>("UseButton");
            var list = view.GetControl<ListBox>("RegionsList");
            var edit = view.GetControl<Button>("EditTextButton");
            var field = view.GetControl<Border>("RegionTextField");
            var fullText = new string('x', 100) + "\nfull tail";
            var retry = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            scenario.Recognize = cancellation => scenario.OcrCalls switch
            {
                2 => Task.FromResult(OcrResult.Success(fullText, "test")),
                3 => Task.FromResult(OcrResult.Failed("synthetic failure")),
                _ => retry.Task.WaitAsync(cancellation)
            };
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => scenario.OcrCalls == 3 && recognize.IsEffectivelyEnabled, token);
            Assert.False(edit.IsEffectivelyVisible);
            window.UpdateLayout();
            ClickOcrControl(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)));
            Assert.True(edit.IsEffectivelyVisible);
            Assert.True(list.IsKeyboardFocusWithin);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert.Null(field.Child);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            var editor = Assert.IsType<TextBox>(field.Child);
            Assert.True(editor.IsFocused);
            Assert.Equal(fullText, editor.Text);
            var copy = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
            editor.RaiseEvent(copy);
            Assert.True(copy.Handled);
            var cut = new RoutedEventArgs(TextBox.CuttingToClipboardEvent);
            editor.RaiseEvent(cut);
            Assert.True(cut.Handled);
            var preview = Assert.IsType<CroppedBitmap>(view.GetControl<Image>("RegionTextPreview").Source);
            Assert.True(preview.SourceRect.Contains(new PixelPoint(260, 355)));
            Assert.False(preview.SourceRect.Contains(new PixelPoint(825, 355)));

            SendRegionEditKey(window, Key.Enter, PhysicalKey.Enter);
            Assert.Equal(fullText + editor.NewLine, editor.Text);
            Assert.True(editor.IsEffectivelyVisible);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(view.IsEffectivelyVisible);
            Assert.True(list.IsKeyboardFocusWithin);
            Assert.Null(field.Child);
            Assert.Equal(0, list.SelectedIndex);
            Assert.Equal(note, draft.Text);

            ClickOcrControl(edit);
            editor = Assert.IsType<TextBox>(field.Child);
            Assert.Equal(fullText, editor.Text);
            editor.Text = " \t\n";
            var applyModifier = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
            SendRegionEditKey(window, Key.Enter, PhysicalKey.Enter, applyModifier);
            Assert.True(editor.IsFocused);
            Assert.Equal(" \t\n", editor.Text);
            Assert.NotEmpty(view.GetControl<TextBlock>("RegionTextError").Text!);

            const string corrected = "  Polaris ";
            editor.Text = corrected;
            list.SelectedIndex = 1;
            use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.IsEffectivelyVisible);
            SendRegionEditKey(window, Key.Enter, PhysicalKey.Enter, applyModifier);
            Assert.True(edit.IsFocused);
            Assert.Equal(0, list.SelectedIndex);
            Assert.Equal(note, draft.Text);
            ClickOcrControl(recognize);
            ClickOcrControl(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0)));
            Assert.True(list.IsKeyboardFocusWithin);
            retry.SetResult(OcrResult.Success("21:45", "test"));
            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible, token);
            Assert.True(list.IsKeyboardFocusWithin);
            Assert.Equal(4, scenario.OcrCalls);
            list.SelectedIndex = 1;
            ClickOcrControl(edit);
            Assert.Equal("21:45", Assert.IsType<TextBox>(field.Child).Text);
            ClickOcrControl(view.GetControl<Button>("CancelTextEditButton"));
            ClickOcrControl(view.GetControl<Button>("UpButton"));
            view.GetControl<ComboBox>("Separator").SelectedIndex = 2;
            ClickOcrControl(use);
            Assert.Equal("21:45\t" + corrected, window.GetControl<TextBox>("PreviewText").Text);
            Assert.Equal(note, draft.Text);
            ClickOcrControl(window.GetControl<Button>("DiscardPreviewButton"));
            Assert.Equal(note, draft.Text);
        });

    /// <summary>Fits the text, preview and actions in the smallest review and closes a dirty edit without publication.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public Task OcrRegionEditingFitsSmallReviewAndClosesPrivately(UiLanguage language) =>
        WithRegionReviewAsync(true, language, async (window, scenario, token) =>
        {
            var view = await PrepareRegionsAsync(window, token);
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("Observation", "test"));
            ClickOcrControl(view.GetControl<Button>("RecognizeButton"));
            var edit = view.GetControl<Button>("EditTextButton");
            await WaitForOcrRegionUiAsync(() => edit.IsEffectivelyVisible, token);
            await CaptureLayout.ResizeAsync(window, 460, 330, token);
            CheckRegionButtons(window, view, "BackButton", "EditTextButton", "UseButton");
            ClickOcrControl(edit);
            CheckRegionButtons(window, view, "CancelTextEditButton", "ApplyTextEditButton");
            var field = Assert.IsType<TextBox>(view.GetControl<Border>("RegionTextField").Child);
            Assert.True(field.Bounds.Width >= 200 && field.Bounds.Height >= 120);
            Assert.True(view.GetControl<Image>("RegionTextPreview").IsEffectivelyVisible);
            Assert.DoesNotContain("shot.ocr", view.GetControl<TextBlock>("RegionTextHeading").Text);
            field.Text = "unapplied";
            window.Close();
        });

    /// <summary>Sends a complete keystroke through the real review input route.</summary>
    private static void SendRegionEditKey(Window window, Key key, PhysicalKey physicalKey,
        RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, physicalKey, null);
        window.KeyRelease(key, modifiers, physicalKey, null);
    }
}
