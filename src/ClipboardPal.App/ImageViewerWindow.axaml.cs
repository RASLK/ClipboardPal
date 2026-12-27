using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>
/// Full-size look at a clip's picture. The card preview is 150px wide, which is enough to
/// recognize a screenshot and not enough to read one — so anything the user actually wants to
/// check (a code snippet, a receipt, small print) had no way of being seen inside the app.
/// </summary>
internal partial class ImageViewerWindow : Window
{
    private readonly ClipItem _item;
    private readonly ILocalizationService _l10n;
    private readonly Func<ClipItem, Task> _copy;
    private readonly Func<ClipItem, Task> _recognize;

    private Bitmap? _bitmap;
    private double _zoom = 1;
    private bool _fitMode = true;
    private Point _panStart;
    private Vector _panOffsetStart;
    private Vector _offset;
    private bool _panning;
    private CancellationTokenSource? _activeSave;
    internal IFeedbackOverlay? SaveFeedback { get; init; }

    /// <summary>
    /// Loads the selected clip at full size and reapplies fitting after viewport layout while fit mode is active
    /// </summary>
    /// <param name="item">Image clip represented by this viewer</param>
    /// <param name="l10n">Translations for viewer actions and accessibility labels</param>
    /// <param name="copy">Callback that copies the original clip</param>
    /// <param name="recognize">Callback that begins region recognition for the clip</param>
    public ImageViewerWindow(
        ClipItem item,
        ILocalizationService l10n,
        Func<ClipItem, Task> copy,
        Func<ClipItem, Task> recognize)
    {
        _item = item;
        _l10n = l10n;
        _copy = copy;
        _recognize = recognize;

        InitializeComponent();

        Title = item.DisplayTitle;
        TitleText.Text = item.DisplayTitle;
        ApplyLocalization();
        LoadBitmap();

        // Fit is only meaningful once the viewport has a size.
        Viewport.SizeChanged += (_, _) =>
        {
            if (_fitMode)
            {
                ApplyFit();
            }
        };
    }

    /// <summary>
    /// Sets translated controls and accessible names without changing the displayed clip title
    /// </summary>
    private void ApplyLocalization()
    {
        OcrButtonText.Text = _l10n["viewer.ocr"];
        ToolTip.SetTip(TopmostButton, _l10n["viewer.stay"]);
        AutomationProperties.SetName(TopmostButton, _l10n["viewer.stay"]);
        AutomationProperties.SetName(CopyButton, _l10n["viewer.copy"]);
        AutomationProperties.SetName(SaveButton, _l10n["viewer.save"]);
        AutomationProperties.SetName(OcrButton, _l10n["viewer.ocr"]);
        ToolTip.SetTip(CopyButton, _l10n["viewer.copy"]);
        ToolTip.SetTip(OcrButton, _l10n["viewer.ocr.tip"]);
        ToolTip.SetTip(SaveButton, _l10n["viewer.save"]);
        FitButton.Content = _l10n["viewer.fit"];
        ActualButton.Content = "100%";
        CloseButton.Content = _l10n["dialog.close"];
        HintText.Text = _l10n["viewer.hint"];
    }

    /// <summary>
    /// Decodes the saved image, releases the file stream, and shows its dimensions or an unavailable marker
    /// </summary>
    private void LoadBitmap()
    {
        if (_item.ImagePath is not { } path || !File.Exists(path))
        {
            SizeText.Text = "—";
            return;
        }

        try
        {
            using var stream = ImagePreview.OpenSource(path);
            _bitmap = new Bitmap(stream);
            Picture.Source = _bitmap;
            SizeText.Text = $"{_bitmap.PixelSize.Width} × {_bitmap.PixelSize.Height}";
            ApplyFit();
        }
        catch
        {
            SizeText.Text = "—";
        }
    }

    /// <summary>Scales the picture to sit inside the viewport, never magnifying past its natural
    /// on-screen size: a small screenshot blown up to fill the window looks broken, not helpful.</summary>
    private void ApplyFit()
    {
        if (_bitmap is null)
        {
            return;
        }

        var available = Viewport.Bounds.Size;
        if (available.Width <= 1 || available.Height <= 1)
        {
            return;
        }

        // Zoom is expressed against the image's own pixels, so the viewport (in layout units)
        // has to be converted before comparing — otherwise "100%" means half size on a 2x display.
        const double padding = 32;
        var scaling = RenderScaling <= 0 ? 1 : RenderScaling;
        var scale = Math.Min(
            (available.Width - padding) * scaling / _bitmap.PixelSize.Width,
            (available.Height - padding) * scaling / _bitmap.PixelSize.Height);

        _fitMode = true;
        _offset = default;
        // Upper bound is the display scale, not 1: on a 2x screen "one image pixel per screen
        // pixel" is half the size the picture is everywhere else, which made a fitted screenshot
        // look shrunken in the middle of an empty window.
        SetZoom(Math.Clamp(scale, 0.05, scaling), keepFitMode: true);
    }

    /// <summary>
    /// Clamps zoom and maps image pixels into layout units at the current display scale
    /// </summary>
    /// <param name="zoom">Requested number of device pixels per image pixel</param>
    /// <param name="keepFitMode">Whether viewport size changes should continue to refit the image</param>
    private void SetZoom(double zoom, bool keepFitMode = false)
    {
        if (_bitmap is null)
        {
            return;
        }

        _zoom = Math.Clamp(zoom, 0.05, 8);
        if (!keepFitMode)
        {
            _fitMode = false;
        }

        // 100% is one image pixel per screen pixel, which on a HiDPI display is half as many
        // layout units — the size the picture really is, not twice it.
        var scaling = RenderScaling <= 0 ? 1 : RenderScaling;
        Picture.Width = _bitmap.PixelSize.Width * _zoom / scaling;
        Picture.Height = _bitmap.PixelSize.Height * _zoom / scaling;
        Picture.RenderTransform = new TranslateTransform(_offset.X, _offset.Y);
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
    }

    /// <summary>
    /// Increases magnification by one toolbar step and leaves auto-fit mode
    /// </summary>
    /// <param name="sender">Zoom-in button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom * 1.25);

    /// <summary>
    /// Decreases magnification by one toolbar step and leaves auto-fit mode
    /// </summary>
    /// <param name="sender">Zoom-out button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom / 1.25);

    /// <summary>
    /// Recomputes the centered fit at the current viewport size
    /// </summary>
    /// <param name="sender">Fit button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Fit_Click(object? sender, RoutedEventArgs e) => ApplyFit();

    /// <summary>
    /// Centers the image and displays one source pixel per device pixel
    /// </summary>
    /// <param name="sender">Actual-size button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Actual_Click(object? sender, RoutedEventArgs e)
    {
        _offset = default;
        SetZoom(1);
    }

    /// <summary>
    /// Closes the viewer and releases its decoded bitmap through the close hook
    /// </summary>
    /// <param name="sender">Close button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// Uses the vertical wheel to change zoom and consumes the wheel event
    /// </summary>
    /// <param name="sender">Viewport that received the wheel event</param>
    /// <param name="e">Wheel delta and routed input state</param>
    private void Viewport_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        SetZoom(_zoom * (e.Delta.Y > 0 ? 1.12 : 1 / 1.12));
        e.Handled = true;
    }

    /// <summary>
    /// Switches between fit and actual size on double-click or captures the pointer for dragging
    /// </summary>
    /// <param name="sender">Viewport that received the press</param>
    /// <param name="e">Click count, pointer, and press location</param>
    private void Viewport_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            // Double click toggles between "see all of it" and "see it truthfully".
            if (Math.Abs(_zoom - 1) < 0.01)
            {
                ApplyFit();
            }
            else
            {
                Actual_Click(sender, e);
            }
            return;
        }

        _panning = true;
        _panStart = e.GetPosition(Viewport);
        _panOffsetStart = _offset;
        e.Pointer.Capture(Viewport);
    }

    /// <summary>
    /// Translates the image by the drag delta from the original pan offset
    /// </summary>
    /// <param name="sender">Viewport receiving pointer motion</param>
    /// <param name="e">Current pointer position</param>
    private void Viewport_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_panning)
        {
            return;
        }

        var delta = e.GetPosition(Viewport) - _panStart;
        _offset = _panOffsetStart + delta;
        Picture.RenderTransform = new TranslateTransform(_offset.X, _offset.Y);
    }

    /// <summary>
    /// Ends the active pan and releases pointer capture
    /// </summary>
    /// <param name="sender">Viewport receiving the release</param>
    /// <param name="e">Released pointer and routed event</param>
    private void Viewport_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _panning = false;
        e.Pointer.Capture(null);
    }

    /// <summary>
    /// Delegates copying to the clip action supplied by the panel
    /// </summary>
    /// <param name="sender">Copy button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Copy_Click(object? sender, RoutedEventArgs e) => await _copy(_item);

    /// <summary>
    /// Closes the viewer before entering region selection so it cannot cover the picker
    /// </summary>
    /// <param name="sender">OCR button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Ocr_Click(object? sender, RoutedEventArgs e)
    {
        // The picker takes over the screen; this window would only be in the way.
        Close();
        await _recognize(_item);
    }

    /// <summary>
    /// Prompts for a destination and streams the original image bytes without re-encoding
    /// </summary>
    /// <param name="sender">Save button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Save_Click(object? sender, RoutedEventArgs e) =>
        await SaveAsync(options => StorageProvider.SaveFilePickerAsync(options));

    /// <summary>Show the same themed result as the editor only after the selected file is complete.</summary>
    /// <param name="pick">Shows the destination picker for the current image</param>
    internal async Task SaveAsync(Func<FilePickerSaveOptions, Task<IStorageFile?>> pick)
    {
        if (_activeSave is not null)
        {
            return;
        }
        using var save = new CancellationTokenSource();
        _activeSave = save;
        SaveButton.IsEnabled = false;
        try
        {
            if (_item.ImagePath is not { } source || !File.Exists(source))
            {
                SaveFeedback?.Flash(FeedbackKind.Failure, caption: _l10n["screenshot.error.file"]);
                return;
            }

            var picker = pick(new FilePickerSaveOptions
            {
                Title = _l10n["viewer.save"],
                SuggestedFileName = $"clipboardpal-{_item.CreatedAt:yyyyMMdd-HHmmss}.png",
                DefaultExtension = "png",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
            });
            using var file = await CaptureDestination.AwaitPickerAsync(picker, save.Token);
            if (file is null || save.IsCancellationRequested)
            {
                return;
            }
            await using var input = File.OpenRead(source);
            await CaptureDestination.SavePickedAsync(
                file: file,
                extension: "png",
                source: input,
                token: save.Token);
        }
        catch (Exception)
        {
            if (!save.IsCancellationRequested)
            {
                SaveFeedback?.Flash(FeedbackKind.Failure, caption: _l10n["screenshot.error.file"]);
            }
            return;
        }
        finally
        {
            _activeSave = null;
            SaveButton.IsEnabled = true;
        }
        if (!save.IsCancellationRequested)
        {
            SaveFeedback?.Flash(FeedbackKind.Success, caption: _l10n["viewer.saved"]);
        }
    }

    /// <summary>
    /// Handles viewer shortcuts for zoom, fit, and dismissal and marks recognized keys as handled
    /// </summary>
    /// <param name="sender">Viewer receiving keyboard input</param>
    /// <param name="e">Key and modifiers supplied by Avalonia</param>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close();
                e.Handled = true;
                break;
            case Key.Add or Key.OemPlus:
                SetZoom(_zoom * 1.25);
                e.Handled = true;
                break;
            case Key.Subtract or Key.OemMinus:
                SetZoom(_zoom / 1.25);
                e.Handled = true;
                break;
            case Key.D0 when e.KeyModifiers is KeyModifiers.None:
                ApplyFit();
                e.Handled = true;
                break;
        }
    }

    /// <summary>
    /// Releases the decoded image when the viewer closes
    /// </summary>
    /// <param name="e">Window close notification</param>
    protected override void OnClosed(EventArgs e)
    {
        _activeSave?.Cancel();
        base.OnClosed(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }
}
