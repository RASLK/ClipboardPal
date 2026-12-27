using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>Shows one private OCR draft and retains it until a confirmed copy succeeds or the review closes.</summary>
internal partial class OcrReviewWindow : Window
{
    private static readonly FontFamily Monospace = new("Cascadia Mono, Menlo, DejaVu Sans Mono, Liberation Mono, Courier New");
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<string, CancellationToken, Task<bool>> _publish;
    private readonly OcrReviewDraft _draft;
    private readonly ILocalizationService _l10n;
    private CancellationTokenSource? _operation;
    private Task _copy = Task.CompletedTask;
    private (OcrReviewDraftMode Mode, string Input, string Output)? _format;

    /// <summary>Displays the original crop and OCR text next to an independently editable copy.</summary>
    internal OcrReviewWindow(OcrReviewDraft draft, Bitmap? preview, ILocalizationService l10n,
        Func<string, CancellationToken, Task<bool>> publish)
    {
        _publish = publish;
        _draft = draft;
        _l10n = l10n;
        InitializeComponent();
        if (draft.StartsWithRegions)
        {
            Width = 900;
            Height = 575;
        }
        Title = l10n["shot.ocr.review"];
        RegionsButton.Content = l10n["shot.ocr.zones.open"];
        RegionsButton.IsVisible = draft.CanRecognizeRegions;
        AppendRegionsButton.Content = l10n["shot.ocr.zones.append"];
        RegionLabel.Text = l10n["shot.ocr.review.region"];
        OriginalLabel.Text = l10n["shot.ocr.review.original"];
        EditorLabel.Text = l10n["shot.ocr.review.edit"];
        AutomationProperties.SetLabeledBy(RegionPreview, RegionLabel);
        AutomationProperties.SetLabeledBy(OriginalText, OriginalLabel);
        AutomationProperties.SetLabeledBy(Editor, EditorLabel);
        AutomationProperties.SetName(FormatMode, l10n["shot.ocr.review.format"]);
        AutomationProperties.SetLabeledBy(PreviewText, EditorLabel);
        CancelButton.Content = l10n["dialog.cancel"];
        CopyButton.Content = l10n["tools.copy"];
        CopyError.Text = l10n["screenshot.error.clipboard"];
        PreviewButton.Content = l10n["shot.ocr.review.preview"];
        DiscardPreviewButton.Content = l10n["shot.ocr.review.back"];
        ApplyPreviewButton.Content = l10n["shot.ocr.review.apply"];
        FormatMode.ItemsSource = Enum.GetValues<OcrReviewDraftMode>().Select(mode => new ComboBoxItem
        {
            Content = l10n[$"shot.ocr.review.mode.{mode}"],
            Tag = mode
        }).ToArray();
        FormatMode.SelectedIndex = 0;
        RegionPreview.Source = preview;
        OriginalText.Text = Editor.Text = draft.OriginalText;
        UpdateDraftControls();
        Deactivated += (_, _) =>
        {
            _escapeHeld = false;
            RegionsView?.ReleaseRegionTextKey();
        };
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, Window_KeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Builds a bounded preview and waits for review on the capture session's UI thread.</summary>
    internal static async Task ShowAsync(OcrReviewDraft draft, ILocalizationService l10n,
        Func<string, CancellationToken, Task<bool>> publish, CancellationToken token)
    {
        using var preview = draft.StartsWithRegions ? null : await Task.Run(() =>
        {
            using var image = draft.OpenImage();
            return ImagePreview.Decode(image, 840, token) ?? throw new InvalidDataException("Invalid OCR crop.");
        }, token);
        token.ThrowIfCancellationRequested();
        await new OcrReviewWindow(draft, preview, l10n, publish).RunAsync(token);
    }

    /// <summary>Closes this window when its capture is cancelled and waits until it releases the preview.</summary>
    internal async Task RunAsync(CancellationToken token)
    {
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _operation = operation;
        using var cancellation = token.Register(() => Dispatcher.UIThread.Post(CloseIfPending));
        try
        {
            token.ThrowIfCancellationRequested();
            Show();
            await _completion.Task;
        }
        finally
        {
            CloseIfPending();
            try
            {
                await _copy;
            }
            finally
            {
                _operation = null;
                if (RegionsView is not null)
                {
                    await RegionsView.DisposeAsync();
                }
            }
        }
        token.ThrowIfCancellationRequested();
    }

    /// <summary>Keeps the review available in the active macOS Space and focuses the editable text.</summary>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (OperatingSystem.IsMacOS())
        {
            MacOverlayPanel.ConfigureHistoryWindow(this);
        }
        if (_draft.StartsWithRegions)
        {
            OpenRegions();
        }
        else
        {
            Editor.Focus();
        }
    }

    /// <summary>Prevents an ordinary close from implying that an already submitted copy was cancelled.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined &&
            !CancelButton.IsEnabled && _operation is { IsCancellationRequested: false })
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    /// <summary>Cancels pending publication and detaches the preview before the caller disposes its bitmap.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _operation?.Cancel();
        RegionPreview.Source = null;
        base.OnClosed(e);
        _completion.TrySetResult();
    }

    /// <summary>Ignores queued cancellation callbacks after the review is already closed.</summary>
    private void CloseIfPending()
    {
        if (!_completion.Task.IsCompleted)
        {
            Close();
        }
    }

    /// <summary>Keeps draft actions in sync with edits.</summary>
    private void Editor_TextChanging(object? sender, TextChangingEventArgs e) => UpdateDraftControls();

    /// <summary>Enables draft actions when editing is active and only formats or copies nonblank text.</summary>
    private void UpdateDraftControls()
    {
        FormatMode.IsEnabled = !RegionsHost.IsVisible && !Editor.IsReadOnly && _format is null;
        RegionsButton.IsEnabled = FormatMode.IsEnabled && _draft.CanRecognizeRegions;
        PreviewButton.IsEnabled = CopyButton.IsEnabled = FormatMode.IsEnabled && !string.IsNullOrWhiteSpace(Editor.Text);
    }

    /// <summary>Describes the selected local format without touching the draft.</summary>
    private void FormatMode_Changed(object? sender, SelectionChangedEventArgs e) => ShowFormatHint();

    /// <summary>Restores the selected mode's guidance when entering the editor.</summary>
    private void ShowFormatHint()
    {
        if (FormatMode.SelectedItem is ComboBoxItem { Tag: OcrReviewDraftMode mode })
        {
            FormatHint.Text = _l10n[$"shot.ocr.review.mode.{mode}.hint"];
        }
    }

    /// <summary>Shows a candidate based on the current edits while keeping the draft intact.</summary>
    private void Preview_Click(object? sender, RoutedEventArgs e)
    {
        if (!PreviewButton.IsEnabled || Editor.Text is not { } input ||
            FormatMode.SelectedItem is not ComboBoxItem { Tag: OcrReviewDraftMode mode })
        {
            return;
        }
        var output = OcrReviewDraftFormatting.Preview(input, mode);
        _format = (mode, input, output);
        EditorLabel.Text = _l10n["shot.ocr.review.preview"];
        if (mode != OcrReviewDraftMode.Code && string.Equals(output, input, StringComparison.Ordinal))
        {
            FormatHint.Text = _l10n["shot.ocr.review.unchanged"];
        }
        SetTextView(PreviewText, mode);
        PreviewText.Text = output;
        Editor.IsVisible = false;
        FormatPreview.IsVisible = true;
        UpdateDraftControls();
        PreviewText.Focus();
    }

    /// <summary>Applies the candidate only if the underlying draft is still the one it was made from.</summary>
    private void ApplyPreview_Click(object? sender, RoutedEventArgs e)
    {
        if (_format is not { } format)
        {
            return;
        }
        if (string.Equals(format.Input, Editor.Text ?? string.Empty, StringComparison.Ordinal))
        {
            SetTextView(Editor, format.Mode);
            Editor.Text = format.Output;
        }
        CloseFormatPreview();
    }

    /// <summary>Discards formatting while retaining the current edits.</summary>
    private void DiscardPreview_Click(object? sender, RoutedEventArgs e) => CloseFormatPreview();

    /// <summary>Restores the draft controls and clears the candidate.</summary>
    private void CloseFormatPreview()
    {
        _format = null;
        FormatTools.IsVisible = true;
        AppendRegionsButton.IsVisible = false;
        ApplyPreviewButton.Content = _l10n["shot.ocr.review.apply"];
        EditorLabel.Text = _l10n["shot.ocr.review.edit"];
        ShowFormatHint();
        PreviewText.Text = null;
        FormatPreview.IsVisible = false;
        Editor.IsVisible = true;
        UpdateDraftControls();
        Editor.Focus();
    }

    /// <summary>Keeps horizontal alignment visible in code, columns and numeric views.</summary>
    private static void SetTextView(TextBox field, OcrReviewDraftMode mode)
    {
        var fixedWidth = mode != OcrReviewDraftMode.Text;
        if (fixedWidth)
        {
            field.FontFamily = Monospace;
        }
        else
        {
            field.ClearValue(TextBox.FontFamilyProperty);
        }
        field.TextWrapping = fixedWidth ? TextWrapping.NoWrap : TextWrapping.Wrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(field,
            fixedWidth ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
    }

    /// <summary>Blocks the text field's own clipboard writes before the review is confirmed.</summary>
    private void KeepDraftPrivate(object? sender, RoutedEventArgs e) => e.Handled = true;

    /// <summary>Dismisses an open format preview or closes the review on Escape.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!_escapeHeld && RegionsHost.IsVisible && RegionsView?.IsRegionTextComposing == true)
            {
                _escapeHeld = true;
                return;
            }
            e.Handled = true;
            if (_escapeHeld || !CancelButton.IsEnabled)
            {
                return;
            }
            _escapeHeld = true;
            if (RegionsHost.IsVisible)
            {
                RegionsView?.Dismiss();
            }
            else if (_format is not null)
            {
                CloseFormatPreview();
            }
            else if (!FormatMode.IsDropDownOpen)
            {
                Close();
            }
            else
            {
                FormatMode.IsDropDownOpen = false;
            }
        }
    }

    /// <summary>Discards the draft without passing any text to the capture session.</summary>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Starts at most one copy attempt with the exact text that the user confirms.</summary>
    private void Copy_Click(object? sender, RoutedEventArgs e)
    {
        var text = Editor.Text;
        if (!RegionsHost.IsVisible && !_draft.CopyUnconfirmed && _format is null && _copy.IsCompleted && _operation is { IsCancellationRequested: false } operation &&
            !string.IsNullOrWhiteSpace(text))
        {
            _copy = CopyAsync(text, operation.Token);
        }
    }

    /// <summary>Closes on successful publication and leaves the same editable draft available after a failure.</summary>
    private async Task CopyAsync(string text, CancellationToken token)
    {
        // A system clipboard write can complete after the OS accepts it, even if the caller cancels.
        CancelButton.IsEnabled = false;
        CopyButton.Content = _l10n["shot.ocr.review.copying"];
        Editor.IsReadOnly = true;
        UpdateDraftControls();
        CopyError.IsVisible = false;
        try
        {
            var copied = await _publish(text, token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            if (copied)
            {
                CancelButton.IsEnabled = true;
                Close();
                return;
            }
            CopyError.IsVisible = true;
            CancelButton.IsEnabled = true;
            if (_draft.CopyUnconfirmed)
            {
                // Closing cannot retract a write that may already have reached the system clipboard.
                CopyError.Text = _l10n["shot.ocr.review.unconfirmed"];
                CopyButton.IsVisible = false;
                CancelButton.Content = _l10n["dialog.close"];
                CancelButton.Focus();
                return;
            }
            CopyButton.Content = _l10n["tools.copy"];
            Editor.IsReadOnly = false;
            UpdateDraftControls();
            Editor.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The closed or superseded review no longer owns this attempt.
        }
    }
}
