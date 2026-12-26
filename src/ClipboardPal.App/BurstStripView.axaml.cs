using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal;

/// <summary>Reviews a completed burst and submits explicit still or range choices to the capture editor.</summary>
public partial class BurstStripView : UserControl
{
    private readonly List<(Button Button, Image Image)> _thumbnails = [];
    private IReadOnlyList<BurstFrame> _frames = [];
    private ILocalizationService? _loc;
    private bool _mp4Available;
    private bool _askDestination;
    private bool _stillOnly;
    private string? _loadErrorKey;
    private bool _exportFailed;

    internal event Action<int>? SelectionChanged;
    internal event Action? UseFrameRequested;
    internal event Action? ExportRequested;
    internal event Action? BackRequested;
    internal event Action<string>? FormatChanged;

    internal int SelectedIndex { get; private set; } = -1;
    internal int FirstIndex { get; private set; } = -1;
    internal int LastIndex { get; private set; } = -1;
    internal int Quality => (int)QualitySlider.Value;
    internal string Format { get; private set; } = "GIF";

    private bool CanEdit => _loc is not null && _frames.Count > 0 && _loadErrorKey is null;
    private bool HasRange => FirstIndex >= 0 && LastIndex > FirstIndex;
    private bool CanUseFrame => CanEdit && PreviewImage.Source is not null;
    private bool CanExport => CanUseFrame && !_stillOnly && HasRange && (Format != "MP4" || _mp4Available);

    /// <summary>Loads the in-editor review controls. The capture editor owns the session and all bitmaps.</summary>
    public BurstStripView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, Strip_KeyDown, RoutingStrategies.Tunnel);
    }

    /// <summary>Opens a burst at the editor's current frame with the full inclusive range selected.</summary>
    internal void Begin(ILocalizationService loc, IReadOnlyList<BurstFrame> frames, int selected, string format,
        bool mp4Available, int quality, bool interrupted, bool askDestination = true)
    {
        End();
        _loc = loc;
        _frames = frames;
        _mp4Available = mp4Available;
        _askDestination = askDestination;
        SelectedIndex = frames.Count == 0 ? -1 : Math.Clamp(selected, 0, frames.Count - 1);
        FirstIndex = frames.Count == 0 ? -1 : 0;
        LastIndex = frames.Count - 1;
        Format = format is "GIF" or "WebP" or "MP4" ? format : "GIF";

        StripTitle.Text = loc["shot.strip.title"];
        InterruptedNotice.Text = loc["shot.strip.interrupted"];
        InterruptedNotice.IsVisible = interrupted;
        KeyboardHint.Text = loc["shot.strip.keys"];
        Mp4Hint.Text = loc["shot.strip.mp4Unavailable"];
        QualityLabel.Text = loc["shot.strip.quality"];
        SetButtonLabel(StartHereButton, loc["shot.strip.start"]);
        SetButtonLabel(EndHereButton, loc["shot.strip.end"]);
        SetButtonLabel(ResetRangeButton, loc["shot.strip.reset"]);
        SetButtonLabel(UseFrameButton, loc["shot.strip.use"]);
        SetButtonLabel(BackButton, loc["shot.strip.back"]);
        AutomationProperties.SetName(this, StripTitle.Text);
        AutomationProperties.SetName(FilmstripScroll, StripTitle.Text);
        AutomationProperties.SetHelpText(FilmstripScroll, KeyboardHint.Text);
        AutomationProperties.SetName(QualitySlider, QualityLabel.Text);
        AutomationProperties.SetHelpText(Mp4Button, mp4Available ? null : Mp4Hint.Text);
        ToolTip.SetTip(Mp4Button, mp4Available ? null : loc["shot.mp4.unavailable"]);
        QualitySlider.Value = Math.Clamp(quality, 1, 100);
        UpdateQuality();
        GifButton.IsChecked = Format == "GIF";
        WebpButton.IsChecked = Format == "WebP";
        Mp4Button.IsChecked = Format == "MP4";

        for (var index = 0; index < frames.Count; index++)
        {
            AddThumbnail(index);
        }

        StripPanel.IsVisible = true;
        if (frames.Count == 0)
        {
            SetError();
        }

        UpdatePreviewCaption();
        UpdatePreviewStatus();
        UpdateRange();
        UpdateActions();
        RevealCurrentThumbnail();
    }

    /// <summary>Makes the filmstrip the keyboard target and reveals the current frame horizontally.</summary>
    internal void FocusCurrent()
    {
        if (_loc is null)
        {
            return;
        }

        Focus();
        RevealCurrentThumbnail();
    }

    /// <summary>Shows a borrowed thumbnail at its timeline position.</summary>
    internal void SetThumbnail(int index, Bitmap bitmap)
    {
        if (_loadErrorKey is null && (uint)index < (uint)_thumbnails.Count)
        {
            _thumbnails[index].Image.Source = bitmap;
        }
    }

    /// <summary>Publishes the current frame's borrowed preview or displays its pending state.</summary>
    internal void SetPreview(int index, Bitmap? bitmap)
    {
        if (!CanEdit || index != SelectedIndex)
        {
            return;
        }

        PreviewImage.Source = bitmap;
        UpdatePreviewStatus();
        UpdateOutputs();
    }

    /// <summary>Keep the remembered MP4 choice visible and let the user opt into an unpadded animation.</summary>
    internal void SetMp4SizeLimit()
    {
        if (_loc is null)
        {
            return;
        }
        _mp4Available = false;
        Mp4Hint.Text = _loc["shot.strip.mp4Size"];
        AutomationProperties.SetHelpText(Mp4Button, Mp4Hint.Text);
        ToolTip.SetTip(Mp4Button, Mp4Hint.Text);
        UpdateActions();
    }

    /// <summary>Keeps still selection available when the burst exceeds the clip export limits.</summary>
    internal void SetStillOnly()
    {
        if (_loc is null)
        {
            return;
        }

        _stillOnly = true;
        _exportFailed = false;
        UpdateOutputs();
        UpdateExportStatus();
    }

    /// <summary>Shows why the preview could not load and disables output for the session.</summary>
    internal void SetError(bool tooLarge = false)
    {
        if (_loc is null)
        {
            return;
        }

        _loadErrorKey = tooLarge ? "shot.strip.tooLarge" : "shot.strip.error";
        _exportFailed = false;
        PreviewImage.Source = null;
        UpdatePreviewStatus();
        UpdateActions();
    }

    /// <summary>Displays export failure while leaving the selected range available to retry.</summary>
    internal void SetExportFailure()
    {
        if (_loc is null || _loadErrorKey is not null || _stillOnly)
        {
            return;
        }

        _exportFailed = true;
        UpdateExportStatus();
    }

    /// <summary>Releases references before the capture editor disposes the bitmaps.</summary>
    internal void End()
    {
        _loc = null;
        _frames = [];
        _mp4Available = false;
        _askDestination = true;
        _stillOnly = false;
        _loadErrorKey = null;
        _exportFailed = false;
        SelectedIndex = FirstIndex = LastIndex = -1;
        StripPanel.IsVisible = false;
        PreviewImage.Source = null;
        UpdatePreviewStatus();
        UpdateOutputs();
        UpdateExportStatus();
        foreach (var (button, image) in _thumbnails)
        {
            button.Click -= Frame_Click;
            image.Source = null;
        }

        _thumbnails.Clear();
        FrameStrip.Children.Clear();
        FilmstripScroll.Offset = default;
        ContentScroll.Offset = default;
    }

    /// <summary>Creates a single focusable filmstrip tile and its capture time.</summary>
    private void AddThumbnail(int index)
    {
        var image = new Image { Stretch = Stretch.Uniform };
        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 4 };
        var number = new TextBlock { Text = $"#{index + 1}", FontSize = 11 };
        number.Classes.Add("strip-frame-index");
        var time = new TextBlock
        {
            Text = FormatText("shot.burst.elapsed", _frames[index].Elapsed.TotalSeconds),
            FontSize = 11,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(time, 1);
        caption.Children.Add(number);
        caption.Children.Add(time);
        var tile = new StackPanel
        {
            Spacing = 3,
            Children = { new Border { Height = 42, Child = image }, caption }
        };
        var button = new Button { Content = tile, Tag = index };
        button.Classes.Add("strip-frame");
        AutomationProperties.SetName(button, FormatText("shot.strip.frame", index + 1, _frames.Count, time.Text!));
        AutomationProperties.SetPositionInSet(button, index + 1);
        AutomationProperties.SetSizeOfSet(button, _frames.Count);
        button.Click += Frame_Click;
        _thumbnails.Add((button, image));
        FrameStrip.Children.Add(button);
    }

    /// <summary>Updates the active timestamp and the accessible name of the large preview.</summary>
    private void UpdatePreviewCaption()
    {
        FrameCaption.Text = SelectedIndex < 0 ? null
            : AutomationProperties.GetName(_thumbnails[SelectedIndex].Button);
        AutomationProperties.SetName(PreviewImage, FrameCaption.Text);
    }

    /// <summary>Shows the pending or failed state in place of unavailable preview pixels.</summary>
    private void UpdatePreviewStatus()
    {
        PreviewStatus.Text = _loc is null || PreviewImage.Source is not null ? null
            : _loc[_loadErrorKey ?? "shot.strip.loading"];
        PreviewStatus.Classes.Set("error", _loadErrorKey is not null);
        PreviewStatus.IsVisible = PreviewStatus.Text is not null;
    }

    /// <summary>Shows the actual export duration and tracks both preview and range highlights.</summary>
    private void UpdateRange()
    {
        try
        {
            RangeSummary.Text = HasRange
                ? FormatText("shot.strip.range", FirstIndex + 1, LastIndex + 1, LastIndex - FirstIndex + 1,
                    BurstExport.Duration(_frames, FirstIndex, LastIndex).TotalSeconds)
                : _frames.Count == 1 ? _loc?["shot.strip.oneFrame"] : null;
        }
        catch (InvalidDataException)
        {
            RangeSummary.Text = null;
            SetError();
        }

        UpdateThumbnails();
    }

    /// <summary>Distinguishes the current preview, range and endpoints, including for assistive technology.</summary>
    private void UpdateThumbnails()
    {
        for (var index = 0; index < _thumbnails.Count; index++)
        {
            var button = _thumbnails[index].Button;
            var current = index == SelectedIndex;
            var inRange = HasRange && index >= FirstIndex && index <= LastIndex;
            var boundary = inRange && (index == FirstIndex || index == LastIndex);
            button.Classes.Set("current", current);
            button.Classes.Set("in-range", inRange);
            button.Classes.Set("boundary", boundary);
            button.IsTabStop = current;
            AutomationProperties.SetItemStatus(button, (current, inRange) switch
            {
                (true, true) => _loc?["shot.strip.currentInRange"],
                (true, false) => _loc?["shot.strip.current"],
                (false, true) => _loc?["shot.strip.inRange"],
                _ => null
            });
        }
    }

    /// <summary>Synchronizes output availability, quality visibility and export status.</summary>
    private void UpdateActions()
    {
        var canEdit = CanEdit;
        var unavailable = Format == "MP4" && !_mp4Available;
        FrameStrip.IsEnabled = canEdit;
        StartHereButton.IsEnabled = canEdit && SelectedIndex < _frames.Count - 1;
        EndHereButton.IsEnabled = canEdit && SelectedIndex > 0;
        ResetRangeButton.IsEnabled = canEdit && HasRange && (FirstIndex > 0 || LastIndex < _frames.Count - 1);
        GifButton.IsEnabled = WebpButton.IsEnabled = canEdit;
        Mp4Button.IsEnabled = canEdit && _mp4Available;
        Mp4Hint.IsVisible = !_mp4Available;
        QualityControls.IsVisible = Format != "GIF";
        QualitySlider.IsEnabled = canEdit && !unavailable;
        var exportLabel = FormatText("shot.strip.save", Format);
        SetButtonLabel(ExportButton, _askDestination ? exportLabel : exportLabel.TrimEnd('…'));
        UpdateOutputs();
        UpdateExportStatus();
    }

    /// <summary>Allows confirmation only after the current preview has arrived.</summary>
    private void UpdateOutputs()
    {
        UseFrameButton.IsEnabled = CanUseFrame;
        ExportButton.IsEnabled = CanExport;
    }

    /// <summary>Shows why export is unavailable or why the last attempt failed.</summary>
    private void UpdateExportStatus()
    {
        ExportStatus.Text = _exportFailed ? _loc?["shot.strip.exportError"]
            : _stillOnly && _loadErrorKey is null ? _loc?["shot.strip.stillOnly"] : null;
        ExportStatus.Classes.Set("error", _exportFailed);
        ExportStatus.IsVisible = ExportStatus.Text is not null;
    }

    /// <summary>Applies a wrapped action label and exposes the same text to assistive technology.</summary>
    private static void SetButtonLabel(Button button, string text)
    {
        if (button.Content is TextBlock label)
        {
            label.Text = text;
        }
        else
        {
            button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        }

        AutomationProperties.SetName(button, text);
    }

    /// <summary>Formats a translated string with the current number formatting.</summary>
    private string FormatText(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, _loc![key], arguments);

    /// <summary>Keeps the visible quality number in sync with the slider.</summary>
    private void UpdateQuality() => QualityValue.Text = $"{Quality}%";

    /// <summary>Uses the completed layout to scroll only the filmstrip to the current tile.</summary>
    private void RevealCurrentThumbnail()
    {
        if ((uint)SelectedIndex >= (uint)_thumbnails.Count || FilmstripScroll.Viewport.Width <= 0)
        {
            return;
        }

        var bounds = _thumbnails[SelectedIndex].Button.Bounds;
        var left = bounds.Left + FrameStrip.Margin.Left;
        var right = bounds.Right + FrameStrip.Margin.Left;
        var offset = FilmstripScroll.Offset.X;
        var width = FilmstripScroll.Viewport.Width;
        var next = left < offset ? left : right > offset + width ? right - width : offset;
        FilmstripScroll.Offset = new Vector(next, 0);
    }

    /// <summary>Updates the large preview before asking the editor to provide its bitmap.</summary>
    private void SelectFrame(int index)
    {
        if (!CanEdit || index == SelectedIndex || (uint)index >= (uint)_frames.Count)
        {
            return;
        }

        SelectedIndex = index;
        PreviewImage.Source = null;
        UpdatePreviewCaption();
        UpdatePreviewStatus();
        UpdateThumbnails();
        UpdateActions();
        RevealCurrentThumbnail();
        SelectionChanged?.Invoke(index);
    }

    /// <summary>Uses left, right, Home and End on the filmstrip without taking input from the format and quality controls.</summary>
    private void Strip_KeyDown(object? sender, KeyEventArgs args)
    {
        var fromThumbnail = args.Source is Button button && button.Classes.Contains("strip-frame");
        if (!CanEdit || args.KeyModifiers != KeyModifiers.None || (!fromThumbnail && args.Source != this))
        {
            return;
        }

        var index = args.Key switch
        {
            Key.Left => Math.Max(0, SelectedIndex - 1),
            Key.Right => Math.Min(_frames.Count - 1, SelectedIndex + 1),
            Key.Home => 0,
            Key.End => _frames.Count - 1,
            _ => -1
        };
        if (index < 0)
        {
            return;
        }

        args.Handled = true;
        SelectFrame(index);
        if (fromThumbnail && (uint)index < (uint)_thumbnails.Count)
        {
            _thumbnails[index].Button.Focus(NavigationMethod.Directional);
        }
    }

    /// <summary>Reduces the preview height on a short display while leaving the timeline and settings scrollable.</summary>
    private void Strip_SizeChanged(object? sender, SizeChangedEventArgs args) =>
        PreviewStage.Height = Math.Clamp(args.NewSize.Height - 280, 82, 240);

    /// <summary>Reveals the initial frame once the new filmstrip extent is known or the viewport resizes.</summary>
    private void Filmstrip_ScrollChanged(object? sender, ScrollChangedEventArgs args)
    {
        if (args.ExtentDelta.X != 0 || args.ViewportDelta.X != 0)
        {
            RevealCurrentThumbnail();
        }
    }

    /// <summary>Selects the timeline position represented by the clicked tile.</summary>
    private void Frame_Click(object? sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: int index })
        {
            SelectFrame(index);
        }
    }

    /// <summary>Moves the start to the current frame and retains at least two export frames.</summary>
    private void StartHere_Click(object? sender, RoutedEventArgs args)
    {
        if (!CanEdit || SelectedIndex >= _frames.Count - 1)
        {
            return;
        }

        FirstIndex = SelectedIndex;
        LastIndex = Math.Max(LastIndex, FirstIndex + 1);
        UpdateRange();
        UpdateActions();
    }

    /// <summary>Moves the end to the current frame and retains at least two export frames.</summary>
    private void EndHere_Click(object? sender, RoutedEventArgs args)
    {
        if (!CanEdit || SelectedIndex == 0)
        {
            return;
        }

        LastIndex = SelectedIndex;
        FirstIndex = Math.Min(FirstIndex, LastIndex - 1);
        UpdateRange();
        UpdateActions();
    }

    /// <summary>Restores the full captured range while keeping the current preview position.</summary>
    private void ResetRange_Click(object? sender, RoutedEventArgs args)
    {
        if (!CanEdit)
        {
            return;
        }

        FirstIndex = 0;
        LastIndex = _frames.Count - 1;
        UpdateRange();
        UpdateActions();
    }

    /// <summary>Reports only a user-initiated switch to a different supported format.</summary>
    private void Format_Click(object? sender, RoutedEventArgs args)
    {
        if (!CanEdit || sender is not RadioButton { Tag: string format } || Format == format ||
            (format == "MP4" && !_mp4Available))
        {
            return;
        }

        Format = format;
        UpdateActions();
        FormatChanged?.Invoke(format);
    }

    /// <summary>Updates the displayed quality when the thumb or keyboard changes the value.</summary>
    private void Quality_Changed(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (_loc is not null)
        {
            UpdateQuality();
        }
    }

    /// <summary>Requests that the editor use the current frame for still capture.</summary>
    private void UseFrame_Click(object? sender, RoutedEventArgs args)
    {
        if (CanUseFrame)
        {
            UseFrameRequested?.Invoke();
        }
    }

    /// <summary>Requests export of the selected inclusive range.</summary>
    private void Export_Click(object? sender, RoutedEventArgs args)
    {
        if (CanExport)
        {
            _exportFailed = false;
            UpdateExportStatus();
            ExportRequested?.Invoke();
        }
    }

    /// <summary>Requests a return to the editor.</summary>
    private void Back_Click(object? sender, RoutedEventArgs args)
    {
        if (_loc is not null)
        {
            BackRequested?.Invoke();
        }
    }
}
