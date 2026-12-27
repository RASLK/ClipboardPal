using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

internal partial class MainWindow
{
    private const int MaxPreviewCharacters = SearchHighlights.MaxCharacters;
    private const int MaxPreviewPixels = 960;
    private readonly SemaphoreSlim _previewDecoder = new(1, 1);
    private (PanelViewMode Mode, CardDensity Density, bool Vertical, bool Beside, bool Compact, bool Tight, bool Narrow, bool ShortPreview)? _panelView;
    private PanelScrollAnchor? _pendingViewAnchor;
    private ClipItem? _previewItem;
    private CancellationTokenSource? _pendingPreview;

    /// <summary>A visible clip and the portion of it already scrolled past the viewport.</summary>
    /// <param name="Clip">Leading clip visible in the previous layout</param>
    /// <param name="ScrolledFraction">Fraction of the leading clip already past the start of the viewport</param>
    /// <param name="VisibleSelection">Selected clip to keep visible if it previously fit entirely in the viewport</param>
    private sealed record PanelScrollAnchor(ClipItem Clip, double ScrolledFraction, ClipItem? VisibleSelection);

    private PanelViewMode CurrentPanelViewMode => _settings.PanelViewMode is PanelViewMode.Rows or PanelViewMode.Preview
        ? _settings.PanelViewMode : PanelViewMode.Cards;

    /// <summary>Returns focus to search before the next view can remove the focused clip control.</summary>
    private void CyclePanelViewMode()
    {
        SearchBox.Focus();
        _settings.PanelViewMode = CurrentPanelViewMode switch
        {
            PanelViewMode.Cards => PanelViewMode.Rows,
            PanelViewMode.Rows => PanelViewMode.Preview,
            _ => PanelViewMode.Cards
        };
    }

    /// <summary>Builds the checked view choices at the top of the options menu.</summary>
    /// <param name="owner">Options flyout to dismiss before applying the chosen view</param>
    /// <returns>A submenu with the current panel view checked</returns>
    private MenuItem BuildPanelViewMenu(MenuFlyout owner)
    {
        var view = new MenuItem { Header = _l10n["panel.layout.title"] };
        (PanelViewMode Mode, string Caption)[] choices =
        [
            (PanelViewMode.Cards, "panel.layout.cards"),
            (PanelViewMode.Rows, "panel.layout.rows"),
            (PanelViewMode.Preview, "panel.layout.preview")
        ];
        foreach (var (mode, caption) in choices)
        {
            view.Items.Add(Choice(_l10n[caption], () =>
            {
                owner.Hide();
                _settings.PanelViewMode = mode;
                SearchBox.Focus();
            }, CurrentPanelViewMode == mode));
        }

        return view;
    }

    /// <summary>Updates the active view and disarms a gesture whose target is about to reflow.</summary>
    /// <param name="sender">Settings instance that raised the notification</param>
    /// <param name="args">Notification identifying the view or density preference that changed</param>
    private void PanelViewModeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(AppSettings.PanelViewMode) or nameof(AppSettings.CardDensity)) || !IsPanelOnScreen)
        {
            return;
        }

        ResetCardPress();
        _clipActions.Cancel();
        var sideDock = _settings.PanelDock is PanelDock.Left or PanelDock.Right;
        ApplyPanelViewMode(
            sideDock: sideDock,
            width: ClientSize.Width,
            height: ClientSize.Height,
            preserveScroll: true);
        RefreshPanelPreview();
    }

    /// <summary>Adapts the virtualized list and preview to the window's available width and height.</summary>
    /// <param name="sideDock">Whether the panel is docked to the left or right edge</param>
    /// <param name="width">Available panel width in device-independent units</param>
    /// <param name="height">Available panel height in device-independent units</param>
    /// <param name="preserveScroll">Whether to capture the current viewport before reflow when it is safe to do so</param>
    private void ApplyPanelViewMode(bool sideDock, double width, double height, bool preserveScroll)
    {
        var mode = CurrentPanelViewMode;
        var rows = mode != PanelViewMode.Cards;
        var preview = mode == PanelViewMode.Preview;
        // Let the legend size the footer in horizontal cards. A taller notice can extend into the
        // content row without reducing the viewport and shifting the next card's action buttons.
        var overlayFooter = !sideDock && !rows && HintBar.IsVisible;
        Grid.SetRow(PanelNotice, sideDock || rows ? 2 : 1);
        Grid.SetRowSpan(PanelNotice, overlayFooter ? 2 : 1);
        // Short horizontal cards have no legend. Put the notice above their action strip.
        PanelNotice.VerticalAlignment = overlayFooter ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        // On a short horizontal panel, putting the preview below the list leaves neither a
        // complete row nor a readable preview. Narrow columns instead use two-line rows.
        var beside = preview && (width >= 760 || height < 300);
        var listWidth = (width - 30) * (beside ? 0.50 : 1);
        var fullCardHeight = ChooseHeaderLayout(sideDock, width, height) switch
        {
            HeaderLayout.Stacked => 350,
            HeaderLayout.Compact => 300,
            _ => 260
        };
        var shape = (Mode: mode, Density: _settings.CardDensity, Vertical: sideDock || rows, Beside: beside,
            Compact: !rows && !sideDock && height < fullCardHeight, Tight: rows && listWidth < 410,
            Narrow: rows && listWidth < 260, ShortPreview: preview && width < 440 && height < 250);
        if (_panelView == shape)
        {
            return;
        }

        CancelPanelMotion();
        if (preserveScroll && _pendingViewAnchor is null && !_viewModel.IsSearching &&
            CapturePanelScrollAnchor() is { } anchor)
        {
            _pendingViewAnchor = anchor;
            Dispatcher.UIThread.Post(() => RestorePanelScrollAnchor(anchor), DispatcherPriority.Loaded);
        }

        _panelView = shape;
        ApplyClipsOrientation(shape.Vertical);
        ClipsList.Classes.Set("compact", shape.Compact);
        ClipsList.Classes.Set("rows", rows);
        ClipsList.Classes.Set("rows-tight", shape.Tight);
        ClipsList.Classes.Set("rows-narrow", shape.Narrow);
        ClipsList.Classes.Set("preview", preview);
        ClipsList.Classes.Set("density-compact", shape.Density == CardDensity.Compact);
        ClipsList.Classes.Set("density-spacious", shape.Density == CardDensity.Spacious);

        ClipsArea.ColumnDefinitions[1].Width = beside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        ClipsArea.RowDefinitions[0].Height = new GridLength(preview && !beside ? 0.85 : 1, GridUnitType.Star);
        ClipsArea.RowDefinitions[1].Height = preview && !beside ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Grid.SetRow(PreviewPane, beside ? 0 : 1);
        Grid.SetColumn(PreviewPane, beside ? 1 : 0);
        PreviewPane.Margin = shape.ShortPreview ? new Thickness(
            left: 5,
            top: 5,
            right: 2,
            bottom: 3)
            : beside ? new Thickness(
                left: 7,
                top: 10,
                right: 2,
                bottom: 5) : new Thickness(
                    left: 10,
                    top: 4,
                    right: 2,
                    bottom: 5);
        PreviewPane.Padding = shape.ShortPreview ? new Thickness(3) : new Thickness(10, 6);
        PreviewHeader.IsVisible = !shape.ShortPreview;
        PreviewType.IsVisible = !shape.Narrow;
    }

    /// <summary>Records the leading visible clip using its identity and its relative viewport position.</summary>
    /// <returns>The leading visible clip and its scroll position, or null when no clip is measurable in the viewport</returns>
    private PanelScrollAnchor? CapturePanelScrollAnchor()
    {
        var viewport = ClipsList.FindAncestorOfType<ScrollContentPresenter>();
        if (viewport is null)
        {
            return null;
        }

        ClipItem? leading = null;
        ClipItem? visibleSelection = null;
        var firstStart = double.PositiveInfinity;
        var fraction = 0d;
        var visibleLength = ClipAxisLength(viewport);
        foreach (var container in ClipsList.GetRealizedContainers())
        {
            if (container.DataContext is not ClipItem clip || container.TranslatePoint(default, viewport) is not { } position)
            {
                continue;
            }

            var start = ClipAxis(position);
            var length = ClipAxisLength(container);
            if (length <= 0 || start + length <= 0 || start >= visibleLength)
            {
                continue;
            }

            if (start < firstStart)
            {
                leading = clip;
                firstStart = start;
                fraction = Math.Max(0, -start / length);
            }
            if (clip.IsSelected && start >= -1 && start + length <= visibleLength + 1)
            {
                visibleSelection = clip;
            }
        }

        return leading is null ? null : new PanelScrollAnchor(leading, fraction, visibleSelection);
    }

    /// <summary>Restores the same part of the list once the new virtualizing layout has measured it.</summary>
    /// <param name="anchor">Saved viewport position and any fully visible selection to restore after reflow</param>
    private void RestorePanelScrollAnchor(PanelScrollAnchor anchor)
    {
        if (!ReferenceEquals(_pendingViewAnchor, anchor))
        {
            return;
        }

        _pendingViewAnchor = null;
        var index = _viewModel.FilteredItems.IndexOf(anchor.Clip);
        if (!IsPanelOnScreen || _viewModel.IsSearching || index < 0)
        {
            return;
        }

        UpdateLayout();
        if (index == 0 && anchor.ScrolledFraction == 0)
        {
            ClipsScroll.Offset = default;
        }
        else
        {
            ClipsList.ScrollIntoView(index);
            UpdateLayout();
            if (ClipsList.FindAncestorOfType<ScrollContentPresenter>() is { } viewport &&
                ClipsList.ContainerFromIndex(index) is { } container &&
                container.TranslatePoint(default, viewport) is { } position)
            {
                var vertical = _clipsVertical == true;
                var oldOffset = vertical ? ClipsScroll.Offset.Y : ClipsScroll.Offset.X;
                var offset = Math.Max(0, oldOffset + ClipAxis(position) + anchor.ScrolledFraction * ClipAxisLength(container));
                ClipsScroll.Offset = vertical ? new Vector(0, offset) : new Vector(offset, 0);
            }
        }

        if (anchor.VisibleSelection is { IsSelected: true } selected)
        {
            var selectedIndex = _viewModel.FilteredItems.IndexOf(selected);
            if (selectedIndex >= 0)
            {
                UpdateLayout();
                ClipsList.ScrollIntoView(selectedIndex);
            }
        }
    }

    /// <summary>Returns a point's coordinate along the clip flow.</summary>
    /// <param name="point">Point already expressed in the coordinate space being measured</param>
    /// <returns>The vertical coordinate for vertical flow, or the horizontal coordinate otherwise</returns>
    private double ClipAxis(Point point) => _clipsVertical == true ? point.Y : point.X;

    /// <summary>Returns a control's arranged size along the clip flow.</summary>
    /// <param name="control">Arranged control to measure along the current scroll axis</param>
    /// <returns>The arranged height for vertical flow, or the arranged width otherwise</returns>
    private double ClipAxisLength(Control control) =>
        _clipsVertical == true ? control.Bounds.Height : control.Bounds.Width;

    /// <summary>Selects a row for inspection without triggering the row's paste or restore gesture.</summary>
    /// <param name="sender">Preview button whose tag identifies the clip to inspect</param>
    /// <param name="e">Routed click event consumed before any paste gesture can use it</param>
    private void PreviewClip_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!IsPanelOnScreen || _viewModel.IsSearching || sender is not Control { Tag: ClipItem clip })
        {
            return;
        }

        _clipActions.Cancel();
        _viewModel.QuickModeReset();
        _viewModel.SelectItem(clip);
        SearchBox.Focus();
    }

    /// <summary>Refreshes content and lets a newer search or selection outrank a pending scroll restore.</summary>
    /// <param name="sender">Panel view model reporting a state change</param>
    /// <param name="args">Notification identifying the changed search, selection, queue, or view state</param>
    private void PanelPreviewStateChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.SearchText) or
            nameof(MainViewModel.HasFilters) or nameof(MainViewModel.UseRegex) or nameof(MainViewModel.Space) ||
            args.PropertyName == nameof(MainViewModel.IsSearching) && _viewModel.IsSearching)
        {
            _pendingViewAnchor = null;
            CancelPanelMotion();
        }
        else if (args.PropertyName is nameof(MainViewModel.QueueCount) or nameof(MainViewModel.QueueTitle) &&
                 PanelEffectsLayer.ActiveKind == PanelMotionKind.Queue)
        {
            CancelPanelMotion();
        }

        if (args.PropertyName is nameof(MainViewModel.SelectedClip) or nameof(MainViewModel.IsEmpty))
        {
            RefreshPanelPreview();
        }
    }

    /// <summary>Installs the current result and keeps the image decode separate from card thumbnails.</summary>
    private void RefreshPanelPreview()
    {
        var item = IsPanelOnScreen && CurrentPanelViewMode == PanelViewMode.Preview && !_viewModel.IsSearching
            ? _viewModel.SelectedOrFirst() : null;
        if (ReferenceEquals(item, _previewItem))
        {
            return;
        }

        ClearPanelPreview();
        if (item is null)
        {
            return;
        }

        _previewItem = item;
        PreviewTitle.HighlightClip = item;
        PreviewText.HighlightClip = item;
        item.PropertyChanged += PreviewClipChanged;
        UpdatePreviewHeading(item);
        PreviewPane.IsVisible = true;
        PreviewTextScroll.IsVisible = !item.IsImage;
        if (item.IsImage)
        {
            _ = LoadPanelPreviewAsync(item.ImagePath);
        }
        else
        {
            var text = item.Text ?? item.LinkUrl ?? string.Empty;
            if (text.Length > MaxPreviewCharacters)
            {
                var limit = char.IsHighSurrogate(text[MaxPreviewCharacters - 1])
                    ? MaxPreviewCharacters - 1 : MaxPreviewCharacters;
                text = text[..limit] + "…";
            }

            PreviewText.Text = text;
        }
        SchedulePanelMotion(PanelMotionKind.Preview, item.Id);
    }

    /// <summary>Updates the localized heading when a clip is renamed or the language changes.</summary>
    /// <param name="sender">Clip supplying the current preview heading</param>
    /// <param name="args">Notification checked for a display title change</param>
    private void PreviewClipChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is ClipItem clip && args.PropertyName == nameof(ClipItem.DisplayTitle))
        {
            UpdatePreviewHeading(clip);
        }
    }

    /// <summary>Writes the selected clip's type and title into the preview header.</summary>
    /// <param name="clip">Clip supplying the display title and localized type label</param>
    private void UpdatePreviewHeading(ClipItem clip)
    {
        PreviewTitle.Text = clip.DisplayTitle;
        PreviewType.Text = _l10n[ClipContentPreview.Classify(clip, out _) switch
        {
            GlyphRole.ClipImage => "type.image",
            GlyphRole.ClipLink => "type.link",
            GlyphRole.ClipCode => "type.code",
            GlyphRole.ClipColor => "type.color",
            _ => "type.text"
        }];
    }

    /// <summary>Decodes one managed image at a time and publishes only the current preview request.</summary>
    /// <param name="path">Path of the clip image, which may be absent</param>
    private async Task LoadPanelPreviewAsync(string? path)
    {
        using var request = new CancellationTokenSource();
        _pendingPreview = request;
        Bitmap? bitmap = null;
        try
        {
            await _previewDecoder.WaitAsync(request.Token);
            try
            {
                bitmap = await Task.Run(() => DecodePanelPreview(path, request.Token), request.Token);
            }
            finally
            {
                _previewDecoder.Release();
            }

            if (ReferenceEquals(_pendingPreview, request) && !request.IsCancellationRequested)
            {
                PreviewImage.Source = bitmap;
                PreviewImage.IsVisible = bitmap is not null;
                PreviewStatus.IsVisible = bitmap is null;
                bitmap = null;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       InvalidOperationException or NotSupportedException)
        {
            if (ReferenceEquals(_pendingPreview, request))
            {
                PreviewStatus.IsVisible = true;
            }
        }
        finally
        {
            bitmap?.Dispose();
            if (ReferenceEquals(_pendingPreview, request))
            {
                _pendingPreview = null;
            }
        }
    }

    /// <summary>Reads the profile's stored PNG without resolving links or contacting a preview service.</summary>
    /// <param name="path">Candidate path to an ordinary PNG in the managed image directory</param>
    /// <param name="token">Cancellation checked before opening and decoding the image</param>
    /// <returns>A bitmap owned by the caller and bounded by the preview size, or null when the path is disallowed or the image header cannot be read</returns>
    private static Bitmap? DecodePanelPreview(string? path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var managedPath = Path.Combine(AppDataPaths.ImagesDirectory, Path.GetFileName(path));
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(path, managedPath, pathComparison) ||
            (File.GetAttributes(managedPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            return null;
        }

        using var stream = ImagePreview.OpenSource(managedPath);
        return ImagePreview.Decode(stream, MaxPreviewPixels, token);
    }

    /// <summary>Invalidates queued layout work and releases any content held by a hidden or closed window.</summary>
    private void ReleasePanelView()
    {
        _pendingViewAnchor = null;
        CancelPanelMotion();
        ClearPanelPreview();
    }

    /// <summary>Cancels a decode, detaches clip events and releases the current image before changing selection.</summary>
    private void ClearPanelPreview()
    {
        _pendingPreview?.Cancel();
        _pendingPreview = null;
        if (_previewItem is not null)
        {
            _previewItem.PropertyChanged -= PreviewClipChanged;
            _previewItem = null;
        }

        PreviewPane.IsVisible = false;
        var bitmap = PreviewImage.Source as Bitmap;
        PreviewImage.Source = null;
        bitmap?.Dispose();
        PreviewImage.IsVisible = false;
        PreviewStatus.IsVisible = false;
        PreviewTextScroll.Offset = default;
        PreviewText.HighlightClip = null;
        PreviewTitle.HighlightClip = null;
        PreviewText.Text = null;
        PreviewTitle.Text = null;
        PreviewType.Text = null;
    }
}
