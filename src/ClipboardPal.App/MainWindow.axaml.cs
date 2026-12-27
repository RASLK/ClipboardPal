using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal;

internal partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly AppSettings _settings;
    private readonly IClipboardWatcher _clipboard;
    private readonly IPasteService _paste;
    internal Func<long> ReadClipboardRevision { get; init; } = ClipboardRevision.Current;
    private readonly Action _openSettings;
    private readonly RegionOcrService _regionOcr;
    private readonly ILocalizationService _l10n;
    private readonly IFeedbackOverlay _feedback;
    private IGlobalHotkeyService? _hotkeys;
    private readonly PasteActionGate _clipActions = new();
    private readonly SemaphoreSlim _clipActionLock = new(1, 1);
    private bool _clipActionsStopped;
    private TaskCompletionSource? _queueHandoff;
    private IPasteTarget? _pasteTarget;
    private bool _panelShown;
    private bool _restoringFocus;
    private nint _activatingWindowsWindow;
    private long _suppressDismissUntil;

    /// <summary>
    /// Initializes a reusable hidden history panel and routes native activation and input into the view model and clipboard actions
    /// </summary>
    /// <param name="viewModel">View model for panel selection, search, and history</param>
    /// <param name="settings">Panel layout, clipboard, and paste preferences</param>
    /// <param name="clipboard">Service that publishes the selected clip</param>
    /// <param name="hotkeys">Global shortcut service supplied by the caller</param>
    /// <param name="paste">Paste service that captures and restores the original foreground target</param>
    /// <param name="openSettings">Callback that opens settings outside the panel</param>
    /// <param name="regionOcr">Service used for cropped-image recognition</param>
    /// <param name="l10n">Translations for the panel and tools</param>
    /// <param name="feedback">Overlay used to show copy and OCR outcomes</param>
    public MainWindow(
        MainViewModel viewModel,
        AppSettings settings,
        IClipboardWatcher clipboard,
        IGlobalHotkeyService hotkeys,
        IPasteService paste,
        Action openSettings,
        RegionOcrService regionOcr,
        ILocalizationService l10n,
        IFeedbackOverlay feedback)
    {
        _viewModel = viewModel;
        _settings = settings;
        _clipboard = clipboard;
        _paste = paste;
        _openSettings = openSettings;
        _regionOcr = regionOcr;
        _l10n = l10n;
        _feedback = feedback;
        InitializeComponent();
        DataContext = viewModel;
        InitializePanelMotion();
        InitializeActionBar();
        InitializeFieldPaste();
        _l10n.LanguageChanged += UpdateCombinationCaption;
        UpdateCombinationCaption();
        _viewModel.PropertyChanged += PanelStateChanged;
        _viewModel.Items.CollectionChanged += HistoryMarksChanged;
        _viewModel.PropertyChanged += PanelPreviewStateChanged;
        _settings.PropertyChanged += MotionPreferenceChanged;
        _settings.PropertyChanged += PanelViewModeChanged;
        ActualThemeVariantChanged += RefreshHeaderArtwork;
        HeaderArtSlot.SizeChanged += RefreshHeaderArtwork;
        PanelBrand.SizeChanged += RefreshHeaderArtwork;
        SizeChanged += PanelSizeChanged;

        ConfigureMotion();
        viewModel.PasteRequested += OnPasteRequested;
        Opacity = 0;
        ShowActivated = false;

        // Route panel commands before the focused control handles them, while leaving text editing to the control.
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(
            routedEvent: KeyUpEvent,
            handler: Window_KeyUp,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        AddHandler(
            routedEvent: PointerPressedEvent,
            handler: (_, _) => _searchSession++,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        SearchBox.AddHandler(
            routedEvent: PointerPressedEvent,
            handler: SearchBox_PointerPressed,
            routes: RoutingStrategies.Tunnel,
            handledEventsToo: true);
        PaletteQuery.PropertyChanged += PaletteQuery_PropertyChanged;
        Activated += (_, _) =>
        {
            _panelActivationPending = false;
            if (_hotkeys is SharpHookHotkeyService hook)
            {
                _localEnter = _heldEnterKeys.Count == 0 ? hook.EnterPresses : Math.Max(_localEnter, hook.EnterPresses);
            }
        };
        // Avalonia raises Activated before updating IsActive. Publish input ownership after the property changes.
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsActiveProperty)
            {
                RefreshPanelHotkeyOwnership();
            }
        };
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.AddWndProcHookCallback(this, ReadWindowsActivationTarget);
        }
    }

    /// <summary>
    /// Applies native macOS window configuration and keeps the initial desktop window hidden during background startup
    /// </summary>
    /// <param name="e">Framework notification that the window was opened</param>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (OperatingSystem.IsMacOS())
        {
            MacOverlayPanel.ConfigureHistoryWindow(this);
        }

        // The desktop lifetime calls Show() even for a background launch.
        if (!_panelShown)
        {
            HidePanelWindow();
        }
    }

    /// <summary>
    /// Connects the panel to quick slot selection, chord badges, and global pointer events
    /// </summary>
    /// <param name="hotkeys">Global shortcut provider raising panel input events</param>
    public void AttachHotkeys(IGlobalHotkeyService hotkeys)
    {
        DetachHotkeys();
        _hotkeys = hotkeys;
        hotkeys.QuickSlotPressed += OnQuickSlot;
        hotkeys.QuickChordChanged += OnQuickChordChanged;
        hotkeys.MousePressed += OnGlobalMousePressed;
    }

    /// <summary>Publishes chord hints only while the matching provider and panel session still own input.</summary>
    /// <param name="active">Whether the global provider reports the quick-slot chord as held</param>
    private void OnQuickChordChanged(bool active)
    {
        var provider = _hotkeys;
        var generation = PanelGeneration;
        Dispatcher.UIThread.Post(() =>
        {
            if (provider is { PanelVisible: true } && ReferenceEquals(provider, _hotkeys) && IsPanelOnScreen && IsActive &&
                generation == PanelGeneration)
            {
                _viewModel.SetQuickSelectActive(active && !PanelCommandsOwnInput);
            }
        });
    }

    /// <summary>Releases provider callbacks on replacement or final window close.</summary>
    private void DetachHotkeys()
    {
        if (_hotkeys is { } provider)
        {
            provider.QuickSlotPressed -= OnQuickSlot;
            provider.QuickChordChanged -= OnQuickChordChanged;
            provider.MousePressed -= OnGlobalMousePressed;
            _hotkeys = null;
        }
    }

    // Animated opacity and IsVisible do not reflect the lifetime of a panel session.
    internal bool IsPanelOnScreen => _panelShown;

    /// <summary>
    /// Dismisses an active panel or opens and activates it when hidden or unfocused
    /// </summary>
    public void TogglePanel() => TogglePanel(DiagnosticReason.Hotkey);

    /// <summary>Routes a toggle with the source that requested activation.</summary>
    /// <param name="reason">Source of the toggle request, forwarded when activation is needed</param>
    internal void TogglePanel(DiagnosticReason reason)
    {
        if (IsPanelOnScreen && IsActive)
        {
            DismissPanel();
        }
        else
        {
            ShowPanel(reason);
        }
    }

    /// <summary>
    /// Reactivates an inactive panel or advances quick-mode selection while the panel owns input
    /// </summary>
    internal void CycleOrReactivate()
    {
        if (PanelCommandsOwnInput)
        {
            return;
        }
        if (!IsActive)
        {
            ShowPanel(DiagnosticReason.Hotkey);
            return;
        }
        _viewModel.QuickModeCycle();
        ScrollSelectedIntoView();
    }

    /// <summary>
    /// Captures the foreground target for a new session, positions the panel in the chosen work area, and focuses search
    /// </summary>
    public void ShowPanel() => ShowPanel(DiagnosticReason.Completed);

    /// <summary>Opens or reactivates the panel and records the source and duration of the request.</summary>
    /// <param name="reason">Source of the activation request for panel diagnostics</param>
    internal void ShowPanel(DiagnosticReason reason)
    {
        if (_clipActionsStopped)
        {
            return;
        }
        if (ExchangeWindow is { IsVisible: true } exchange)
        {
            exchange.Activate();
            return;
        }
        if (ComparisonWindow is { IsVisible: true } comparison)
        {
            comparison.Activate();
            return;
        }
        if (LibraryWindow is { } collections)
        {
            if (!collections.IsActive)
            {
                DisposePasteTarget();
            }
            collections.Activate();
            return;
        }
        // An inactive panel can remain open when auto-hide is disabled. Start a fresh
        // session so a pending quick-mode commit cannot reach the new foreground app.
        var started = PanelDiagnostics?.Timestamp();
        if (IsPanelOnScreen && !IsActive)
        {
            HidePanel(preservePendingAction: false, DiagnosticReason.FocusLost);
        }
        _clipActions.Cancel();
        if (!IsPanelOnScreen)
        {
            // The dock may have changed since dismissal. Set the entry position while
            // transitions are disabled and the window still cannot receive input.
            PanelBorder.RenderTransform = DockEntryOffset(_settings.PanelDock);
            AdvancePanelGeneration();
            _panelActivationPending = true;
            _pasteTarget?.Dispose();
            var x11Window = OperatingSystem.IsLinux() && TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle
                ? handle.Handle
                : 0;
            _pasteTarget = _paste.CaptureForegroundTarget(x11Window);
            _heldEnterKeys.Clear();
            _editingSearch = false;
            _heldPanelShortcuts.Clear();
            _rejectedFirstPress = null;
            _lastActivated = null;
            _deferredSingleClick = null;
        }

        _panelShown = true;
        PaletteShortcutLabel.Text = FormatPanelGesture(Key.K, KeyModifiers.Control, "K");
        Topmost = _settings.KeepWindowOnTop;

        ConfigureMotion();
        var pointer = _settings.OpenAtPointer ? PanelPointer() : null;
        var screen = (pointer is { } point ? Screens.ScreenFromPoint(point) : null) ?? Screens.Primary;
        var area = screen?.WorkingArea ?? new PixelRect(
            x: 0,
            y: 0,
            width: 1280,
            height: 800);
        var scale = OperatingSystem.IsMacOS() ? 1 : screen?.Scaling ?? 1;
        var placement = PanelPlacement.Calculate(
            area: area,
            scale: scale,
            dock: _settings.PanelDock,
            height: _settings.PanelHeight);
        Width = placement.Size.Width;
        Height = placement.Size.Height;
        Position = placement.Position;
        var isSideDock = _settings.PanelDock is PanelDock.Left or PanelDock.Right;

        switch (_settings.PanelDock)
        {
            case PanelDock.Bottom:
                PanelBorder.CornerRadius = new CornerRadius(
                    topLeft: 16,
                    topRight: 16,
                    bottomRight: 0,
                    bottomLeft: 0);
                PanelBorder.BorderThickness = new Thickness(
                    left: 1,
                    top: 1,
                    right: 1,
                    bottom: 0);
                break;
            case PanelDock.Top:
                PanelBorder.CornerRadius = new CornerRadius(
                    topLeft: 0,
                    topRight: 0,
                    bottomRight: 16,
                    bottomLeft: 16);
                PanelBorder.BorderThickness = new Thickness(
                    left: 1,
                    top: 0,
                    right: 1,
                    bottom: 1);
                break;
            case PanelDock.Left:
                PanelBorder.CornerRadius = new CornerRadius(
                    topLeft: 0,
                    topRight: 16,
                    bottomRight: 16,
                    bottomLeft: 0);
                PanelBorder.BorderThickness = new Thickness(
                    left: 0,
                    top: 1,
                    right: 1,
                    bottom: 1);
                break;
            case PanelDock.Right:
                PanelBorder.CornerRadius = new CornerRadius(
                    topLeft: 16,
                    topRight: 0,
                    bottomRight: 0,
                    bottomLeft: 16);
                PanelBorder.BorderThickness = new Thickness(
                    left: 1,
                    top: 1,
                    right: 0,
                    bottom: 1);
                break;
        }

        ApplyHeaderLayout(isSideDock, Width, Height);
        ApplyPanelViewMode(
            sideDock: isSideDock,
            width: Width,
            height: Height,
            preserveScroll: false);
        UpdatePauseState();

        ToolTip.SetTip(PanelBrand,
            string.Format(_viewModel.Loc["hint.panel"], _settings.Hotkey.ModifiersLabel()));
        PreparePanelSearch();
        ResumeFieldPaste();
        RefreshActionBar();

        // Prevent tray-click / focus races from instantly dismissing the panel.
        Volatile.Write(ref _suppressDismissUntil, Environment.TickCount64 + 600);

        Opacity = 1;
        PanelBorder.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Identity;
        Show();
        Activate();

        // The window is hidden (not closed) between uses, so the strip's scroll offset survives
        // by default; reset it to the first card unless the user opted to keep their spot.
        if (!_settings.RememberCardPosition)
        {
            ClipsScroll.Offset = new Vector(0, 0);
        }

        if (_settings.SelectLastOnOpen && !_settings.RememberCardPosition)
        {
            _viewModel.SelectLast();
        }
        if (!_viewModel.IsSearching)
        {
            RestoreSelectionAfterSearch();
        }
        RefreshPanelPreview();

        if (FieldSurface.IsVisible)
        {
            FocusFieldAction();
        }
        else
        {
            SearchBox.Focus();
        }

        RefreshPanelHotkeyOwnership();
        PanelDiagnostics?.RecordOperation(DiagnosticStage.PanelShow, reason, started);
    }

    /// <summary>
    /// Reads the cursor position in the desktop coordinates used to choose the panel's display
    /// </summary>
    /// <returns>The desktop pointer position used to choose the display, or null when no position is available</returns>
    private PixelPoint? PanelPointer()
    {
        if (OperatingSystem.IsMacOS())
        {
            var mouse = MacOverlayPanel.PointerInCocoa();
            var position = MacOverlayPanel.ToCocoaFrame(new Rect(mouse, default(Size))).Position;
            return new PixelPoint((int)Math.Floor(position.X), (int)Math.Floor(position.Y));
        }
        if (OperatingSystem.IsWindows())
        {
            return WindowsScreenCapture.PointerPosition();
        }
        return _hotkeys is IPointerTracker pointer && pointer.TryGetPosition(out var x, out var y)
            ? new PixelPoint(x, y) : null;
    }

    private bool? _clipsVertical;
    private HeaderLayout? _headerLayout;

    private enum HeaderLayout { Horizontal, Compact, Stacked }

    /// <summary>Reflows the header when the visible panel's client size changes.</summary>
    /// <param name="sender">Panel whose client area changed</param>
    /// <param name="e">Notification supplying the new client size for the header and clip layout</param>
    private void PanelSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (IsPanelOnScreen)
        {
            var sideDock = _settings.PanelDock is PanelDock.Left or PanelDock.Right;
            ApplyHeaderLayout(sideDock, e.NewSize.Width, e.NewSize.Height);
            ApplyPanelViewMode(
                sideDock: sideDock,
                width: e.NewSize.Width,
                height: e.NewSize.Height,
                preserveScroll: true);
        }
    }

    /// <summary>Apply a motion preference change even if the panel stays open beside the settings window.</summary>
    /// <param name="sender">Settings instance that raised the notification</param>
    /// <param name="args">Notification identifying the reduced-motion or panel-effects preference</param>
    private void MotionPreferenceChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_panelShown && args.PropertyName is nameof(AppSettings.ReducePanelMotion) or nameof(AppSettings.PanelEffects))
        {
            ConfigureMotion();
        }
    }

    /// <summary>Stop the slide and looping OCR pulse while the reusable panel is hidden or motion is reduced.</summary>
    private void ConfigureMotion()
    {
        var reduced = !_panelShown || PanelMotionIsReduced;
        RefreshPanelMotionPreferences();
        Classes.Set("reduced", reduced);
        if (reduced)
        {
            PanelBorder.Transitions = null;
        }
        else
        {
            PanelBorder.Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.TransformOperationsTransition
                {
                    Property = Border.RenderTransformProperty,
                    Duration = TimeSpan.FromMilliseconds(_settings.PanelEffects == PanelEffects.Subtle ? 90 : 165),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut()
                }
            };
        }
    }

    /// <summary>
    /// Switches the virtualized clip layout and scroll direction when the flow changes
    /// </summary>
    /// <param name="vertical">Whether clips flow vertically</param>
    private void ApplyClipsOrientation(bool vertical)
    {
        if (_clipsVertical == vertical)
        {
            return;
        }
        _clipsVertical = vertical;

        ClipsScroll.HorizontalScrollBarVisibility = vertical
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
        ClipsScroll.VerticalScrollBarVisibility = vertical
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;

        // Replacing ItemsPanel in Avalonia 11.3 leaves the previous presenters in the logical tree.
        // Change the orientation of the existing virtualizer and recalculate its viewport instead.
        ClipsList.Classes.Set("vertical", vertical);
        ClipsList.ItemsPanelRoot?.InvalidateMeasure();
        Classes.Set("vertical-clips", vertical);
    }

    /// <summary>
    /// Gives search its own row when the field, space tabs and actions cannot all fit horizontally.
    /// </summary>
    /// <param name="sideDock">Whether the panel is docked to a vertical screen edge</param>
    /// <param name="width">Panel width available for the header and search field</param>
    /// <param name="height">Panel height available for toolbar rows and cards</param>
    private void ApplyHeaderLayout(bool sideDock, double width, double height)
    {
        var layout = ChooseHeaderLayout(sideDock, width, height);
        if (_headerLayout == layout)
        {
            ApplySearchSizing(sideDock, width, height);
            return;
        }

        _headerLayout = layout;
        HeaderGrid.ColumnDefinitions.Clear();
        HeaderGrid.RowDefinitions.Clear();
        HeaderBrandSearch.ColumnDefinitions.Clear();
        HeaderBrandSearch.RowDefinitions.Clear();

        if (layout != HeaderLayout.Horizontal)
        {
            var stacked = layout == HeaderLayout.Stacked;
            HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            if (!stacked)
            {
                HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            }
            HeaderGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            HeaderGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            if (stacked)
            {
                HeaderGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            }

            Grid.SetRow(HeaderBrandSearch, 0);
            Grid.SetColumn(HeaderBrandSearch, 0);
            Grid.SetColumnSpan(HeaderBrandSearch, stacked ? 1 : 2);

            Grid.SetRow(SpaceSwitcher, 1);
            Grid.SetColumn(SpaceSwitcher, 0);
            Grid.SetColumnSpan(SpaceSwitcher, 1);

            Grid.SetRow(HeaderActions, stacked ? 2 : 1);
            Grid.SetColumn(HeaderActions, stacked ? 0 : 1);
            Grid.SetColumnSpan(HeaderActions, 1);

            HeaderBrandSearch.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            HeaderBrandSearch.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            HeaderBrandSearch.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Grid.SetRow(SearchAndPrimaryAction, 1);
            Grid.SetColumn(SearchAndPrimaryAction, 0);

            SpaceSwitcher.HorizontalAlignment = stacked ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            SpaceSwitcher.Margin = stacked ? new Thickness(
                left: 0,
                top: 0,
                right: 0,
                bottom: 8) : new Thickness(
                    left: 0,
                    top: 0,
                    right: 8,
                    bottom: 0);
            SpaceSwitcher.Classes.Add("side-compact");

            HeaderActions.HorizontalAlignment = HorizontalAlignment.Right;
            HeaderActions.Margin = new Thickness(0);
        }
        else
        {
            HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            HeaderGrid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));

            Grid.SetRow(HeaderBrandSearch, 0);
            Grid.SetColumn(HeaderBrandSearch, 0);
            Grid.SetColumnSpan(HeaderBrandSearch, 1);

            Grid.SetRow(SpaceSwitcher, 0);
            Grid.SetColumn(SpaceSwitcher, 1);
            Grid.SetColumnSpan(SpaceSwitcher, 1);

            Grid.SetRow(HeaderActions, 0);
            Grid.SetColumn(HeaderActions, 2);
            Grid.SetColumnSpan(HeaderActions, 1);

            HeaderBrandSearch.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            HeaderBrandSearch.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)) { MaxWidth = 448 });
            Grid.SetRow(SearchAndPrimaryAction, 0);
            Grid.SetColumn(SearchAndPrimaryAction, 1);

            SpaceSwitcher.HorizontalAlignment = HorizontalAlignment.Center;
            SpaceSwitcher.Margin = new Thickness(14, 0);
            SpaceSwitcher.Classes.Remove("side-compact");

            HeaderActions.HorizontalAlignment = HorizontalAlignment.Right;
            HeaderActions.Margin = new Thickness(0);
        }

        ApplySearchSizing(sideDock, width, height);
    }

    /// <summary>A third toolbar row fits only when the panel has room for a full card below it.</summary>
    /// <param name="sideDock">Whether the side dock requires a stacked header</param>
    /// <param name="width">Width used to distinguish narrow and horizontal layouts</param>
    /// <param name="height">Height used to decide whether a narrow panel can fit an extra toolbar row</param>
    /// <returns>The stacked, compact, or horizontal arrangement that fits the current placement</returns>
    private static HeaderLayout ChooseHeaderLayout(bool sideDock, double width, double height) =>
        sideDock || (width < 440 && height >= 350) ? HeaderLayout.Stacked :
        width < 900 ? HeaderLayout.Compact : HeaderLayout.Horizontal;

    /// <summary>Keeps search usable at narrower widths, and leaves room for the name when it fits.</summary>
    /// <param name="sideDock">Whether to keep the brand visible and space vertical header rows</param>
    /// <param name="width">Panel width used for the search, tab labels, and result count</param>
    /// <param name="height">Panel height used to fit the header and keyboard hints around the cards</param>
    private void ApplySearchSizing(bool sideDock, double width, double height)
    {
        var compact = _headerLayout != HeaderLayout.Horizontal;
        var shortPanel = _headerLayout == HeaderLayout.Compact && height < 230;
        HeaderBrandSearch.Margin = compact && !shortPanel ? new Thickness(
            left: 0,
            top: 0,
            right: 0,
            bottom: 8) : new Thickness(0);
        var inset = _headerLayout == HeaderLayout.Compact && width < 360 ? 5 : 14;
        PanelBorder.Padding = shortPanel ? new Thickness(
            left: inset,
            top: 4,
            right: inset,
            bottom: 2) : new Thickness(
                left: inset,
                top: 12,
                right: inset,
                bottom: 9);
        HeaderCount.IsVisible = _headerLayout != HeaderLayout.Compact || width >= 580;
        PauseCaption.IsVisible = width >= 1160;
        // A wrapped keyboard legend yields to a complete card, including its action buttons.
        HintBar.IsVisible = height >= (_headerLayout switch
        {
            HeaderLayout.Stacked => 430,
            HeaderLayout.Compact => 370,
            _ => 290
        });
        ArrangeActionBar(width);
        PanelBrand.IsVisible = sideDock || !compact;
        HintText.IsVisible = sideDock || width >= 1080;
        HeaderBrandSearch.ColumnSpacing = PanelBrand.IsVisible ? 16 : 0;
        HeaderBrandSearch.RowSpacing = sideDock ? 9 : 0;
        // The middle tab must shrink without covering the action buttons. At the
        // narrowest widths the search field owns the result counter.
        var iconTabs = _headerLayout == HeaderLayout.Compact && width < 580;
        HistoryTabLabel.IsVisible = TrashTabLabel.IsVisible = !iconTabs;
        var tight = _headerLayout == HeaderLayout.Stacked || iconTabs;
        SpaceSwitcher.Classes.Set("narrow-tabs", tight);
        var history = SpaceSwitcherTabs.ColumnDefinitions[0];
        if (history.Width.IsStar != tight)
        {
            SpaceSwitcherTabs.ColumnDefinitions = new ColumnDefinitions(tight ? "*,1.55*,*" : "Auto,*,Auto");
        }
        SearchBorder.MaxWidth = compact ? double.PositiveInfinity : 448;
        SearchBorder.HorizontalAlignment = HorizontalAlignment.Stretch;
        RefreshHeaderArtwork(this, EventArgs.Empty);
    }

    /// <summary>Fits ambient artwork after a full search field, or alongside the title on a side dock.</summary>
    /// <param name="sender">Panel refreshing its header layout or resolved palette</param>
    /// <param name="e">Theme-change notification, or an empty notification after sizing</param>
    private void RefreshHeaderArtwork(object? sender, EventArgs e)
    {
        Classes.Set("winter", ActualThemeVariant == App.NewYearTheme);
        var available = HeaderArtSlot.Bounds.Width - PanelBrand.Bounds.Width - 12;
        if (_headerLayout == HeaderLayout.Horizontal)
        {
            available -= HeaderBrandSearch.ColumnSpacing + SearchBorder.MaxWidth;
        }
        HeaderArtwork.Width = HeaderArtwork.FitHeaderArtwork(available, ThemeScene.Resolve(ActualThemeVariant));
        Canvas.SetRight(HeaderArtwork, Math.Max(0, (available - HeaderArtwork.Width) / 2));
        HeaderArtwork.IsVisible = PanelBrand.IsVisible && HeaderArtwork.Width > 0;
    }

    /// <summary>Closes an active panel on Escape or toggle, without performing a clip action.</summary>
    private void DismissPanel()
    {
        if (!OperatingSystem.IsMacOS() || _pasteTarget is null)
        {
            HidePanel(preservePendingAction: false, DiagnosticReason.Dismissed);
            return;
        }

        // AppKit can leave the app in front with no key window. Retain the target across
        // teardown only on explicit dismissal. A click elsewhere chooses its own target.
        using var target = _pasteTarget;
        _pasteTarget = null;
        HidePanel(preservePendingAction: false, DiagnosticReason.Dismissed);
        _paste.RestoreFocus(target);
    }

    /// <summary>
    /// Ends the visible panel session, cancels its pending action, and releases its paste target
    /// </summary>
    public void HidePanel() => HidePanel(preservePendingAction: false, DiagnosticReason.Dismissed);

    /// <summary>
    /// Clears transient panel state and hides the reusable window, optionally retaining an in-flight action and its target
    /// </summary>
    /// <param name="preservePendingAction">Whether a copy or paste already in progress still owns the captured target</param>
    /// <param name="reason">The fixed category for the panel dismissal.</param>
    private void HidePanel(bool preservePendingAction, DiagnosticReason reason)
    {
        var started = PanelDiagnostics?.Timestamp();
        var wasShown = RevokePanelInput();
        if (!preservePendingAction)
        {
            _clipActions.Cancel();
            DisposePasteTarget();
        }

        ClosePanelLibrary();
        _panelMenu?.Hide();
        HidePanelWindow();
        if (FieldSurface.IsVisible || _fieldStep is not null || _fieldNotice is not null)
        {
            if (preservePendingAction)
            {
                HideFieldSurface();
            }
            else
            {
                EndFieldPaste();
            }
        }
        ReleasePanelView();
        ClearActionTarget();
        ConfigureMotion();
        CloseCommandPalette(restoreFocus: false);
        _searchSession++;
        _changingQuery = false;
        _selectionAfterSearch = null;
        _lastActivated = null;
        _deferredSingleClick = null;
        _pauseTimer?.Dispose();
        _pauseTimer = null;
        ClearCombination();
        ResetCardPress();
        _rejectedFirstPress = null;
        _viewModel.QuickModeReset();
        _viewModel.SuspendSearchForPanelHide();
        if (wasShown)
        {
            PanelDiagnostics?.RecordOperation(DiagnosticStage.PanelHide, reason, started);
        }
    }

    /// <summary>Hides the reusable desktop window without ending a pending clipboard action.</summary>
    private void HidePanelWindow() => Hide();

    /// <summary>
    /// Disposes the native paste target and clears the session reference
    /// </summary>
    private void DisposePasteTarget()
    {
        _pasteTarget?.Dispose();
        _pasteTarget = null;
    }

    /// <summary>
    /// Unsubscribes from panel state, removes the Windows window hook, and cancels pending paste work
    /// </summary>
    /// <param name="e">Framework notification that the window has closed</param>
    protected override void OnClosed(EventArgs e)
    {
        var started = PanelDiagnostics?.Timestamp();
        _clipActionsStopped = true;
        RevokePanelInput();
        StopRegionOcr();
        DisposePanelMotion();
        DisposeActionBar();
        ExchangeWindow?.Close();
        EndFieldPaste();
        DetachHotkeys();
        _l10n.LanguageChanged -= UpdateCombinationCaption;
        ComparisonWindow?.Close();
        _viewModel.PasteRequested -= OnPasteRequested;
        _viewModel.PropertyChanged -= PanelStateChanged;
        _viewModel.Items.CollectionChanged -= HistoryMarksChanged;
        _viewModel.PropertyChanged -= PanelPreviewStateChanged;
        _settings.PropertyChanged -= MotionPreferenceChanged;
        _settings.PropertyChanged -= PanelViewModeChanged;
        ReleasePanelView();
        PaletteQuery.PropertyChanged -= PaletteQuery_PropertyChanged;
        _pauseTimer?.Dispose();
        if (OperatingSystem.IsWindows())
        {
            Win32Properties.RemoveWndProcHookCallback(this, ReadWindowsActivationTarget);
        }
        _clipActions.Cancel();
        DisposePasteTarget();
        base.OnClosed(e);
        PanelDiagnostics?.RecordOperation(DiagnosticStage.PanelClose, DiagnosticReason.Completed, started);
    }

    /// <summary>Where the panel starts its slide-in from: just outside the edge it docks to.</summary>
    /// <param name="dock">Screen edge from which the panel enters</param>
    /// <returns>A translation placing the panel just outside its docked edge</returns>
    private static Avalonia.Media.Transformation.TransformOperations DockEntryOffset(PanelDock dock) =>
        Avalonia.Media.Transformation.TransformOperations.Parse(dock switch
        {
            PanelDock.Top => "translateY(-10px)",
            PanelDock.Left => "translateX(-10px)",
            PanelDock.Right => "translateX(10px)",
            _ => "translateY(10px)"
        });

    /// <summary>
    /// Commits a quick-mode candidate only while the panel still owns input and no search, popup, or text combination supersedes it
    /// </summary>
    /// <param name="item">Clip selected by quick-mode navigation</param>
    public void CommitClip(ClipItem item)
    {
        if (IsPanelOnScreen && IsActive && !_viewModel.IsSearching && _combined.Count == 0 && !PanelCommandsOwnInput)
        {
            _ = ApplyClipActionAsync(item, _settings.QuickSlotAction, fromKeyboardTrigger: true);
        }
    }

    /// <summary>
    /// Runs an ordinary paste for the clip selected by the view model
    /// </summary>
    /// <param name="item">Clip requested by the current panel action</param>
    private async void OnPasteRequested(ClipItem item) =>
        await ApplyClipActionAsync(item, ClipAction.Paste);

    /// <summary>
    /// Resolves and commits the visible card represented by a global quick slot once panel state allows it
    /// </summary>
    /// <param name="slot">One-based number reported by the shortcut</param>
    private void OnQuickSlot(int slot)
    {
        if (!IsPanelOnScreen || !IsActive || _viewModel.IsSearching || _combined.Count > 0 || PanelCommandsOwnInput ||
            _viewModel.ItemFromSlot(slot) is not { } item)
        {
            return;
        }

        _viewModel.SelectItem(item);
        _ = ApplyClipActionAsync(item, _settings.QuickSlotAction, fromKeyboardTrigger: true);
    }

    /// <summary>
    /// Waits briefly for released shortcut modifiers before posting a synthesized paste
    /// </summary>
    /// <param name="cancellationToken">Token canceled when the current panel action is revoked</param>
    /// <returns>Whether the wait ended because no shortcut modifiers were reported as held</returns>
    private async Task<bool> WaitForModifiersAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (_hotkeys?.AnyModifierDown == true)
        {
            if (Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(600))
            {
                return false;
            }
            await Task.Delay(20, cancellationToken);
        }

        return true;
    }

    /// <summary>Rejects new gestures, revokes unpublished work and waits for handoff and dialog cleanup.</summary>
    internal Task StopClipActionsAsync()
    {
        var started = PanelDiagnostics?.Timestamp();
        _clipActionsStopped = true;
        var wasShown = RevokePanelInput();
        StopRegionOcr();
        ClosePanelClearConfirmation();
        EndFieldPaste();
        _clipActions.Cancel();
        ComparisonWindow?.Close();
        ExchangeWindow?.Close();
        ToolsEditor?.Close();
        return Task.WhenAll(PendingFieldPaste, _queueHandoff?.Task ?? Task.CompletedTask,
            HideForShutdownAsync(CloseLibraryForShutdownAsync(), wasShown, started), PendingComparison, PendingExchange);
    }

    /// <summary>
    /// Serializes clipboard writes, rejects stale input, and consumes a queued clip only after a paste event posts
    /// </summary>
    /// <param name="item">Clip to copy, paste, or restore from trash</param>
    /// <param name="action">Requested normal or plain-text clip action</param>
    /// <param name="fromKeyboardTrigger">Whether physical shortcut modifiers may still be held</param>
    /// <param name="waitForSecondClick">Optional interval during which a second click can replace the action</param>
    /// <param name="enterReceipt">Native event sequence assigned to a validated Enter press</param>
    /// <param name="textOnly">Explicit text payload for a command that cannot publish the original clip</param>
    /// <param name="field">Single confirmation tied to a captured window and an ordered queue revision</param>
    /// <returns>The action status and, for an advancing field paste, the next field step</returns>
    private async Task<ClipActionOutcome> ApplyClipActionAsync(
        ClipItem item, ClipAction action, bool fromKeyboardTrigger = false, TimeSpan? waitForSecondClick = null,
        long? enterReceipt = null, string? textOnly = null, FieldPasteStep? field = null)
    {
        if (_clipActionsStopped || !IsPanelOnScreen || _viewModel.IsSearching ||
            (field is null ? FieldSurface.IsVisible || _fieldSending :
                !ReferenceEquals(_fieldStep, field) || !_fieldSending || !FieldSurface.IsVisible ||
                !ReferenceEquals(field.Item, item) || !_viewModel.IsFieldCurrent(field)))
        {
            return default;
        }

        if (item.IsInTrash)
        {
            if (textOnly is not null)
            {
                return default;
            }
            _viewModel.RestoreCommand.Execute(item);
            return new(ClipDispatch.Handled);
        }

        var isPaste = action is ClipAction.Paste or ClipAction.PasteAsPlainText;
        if (!isPaste && action is not (ClipAction.Copy or ClipAction.CopyAsPlainText))
        {
            return default;
        }

        var target = _pasteTarget;
        var inputSequence = enterReceipt ?? _hotkeys?.InputSequence;
        var inQueue = _viewModel.IsQueueSpace;
        var sourceQueue = inQueue ? _viewModel.NamedQueue : null;
        var fromQueue = isPaste && inQueue;
        if (fromQueue && (_queueHandoff is not null || _viewModel.NamedQueueBusy || _viewModel.NamedQueueNeedsReload ||
            (field is null && !_viewModel.FilteredItems.Contains(item))))
        {
            return default;
        }
        var consumeFromQueue = fromQueue && _settings.QueueRemoveAfterPaste;
        var panelGeneration = PanelGeneration;
        var operation = _clipActions.Begin();
        var operationStarted = Stopwatch.GetTimestamp();
        using var limit = new CancellationTokenSource(ClipActionTimeout);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(operation.Token, limit.Token);
        var cancellationToken = deadline.Token;
        var diagnosticStarted = PanelDiagnostics?.Timestamp();
        var stage = (int)DiagnosticStage.ClipWait;
        var reason = DiagnosticReason.Rejected;
        var reported = 0;
        // Even a native call that has not returned must stop owning the gesture at the deadline.
        // Keep the clipboard lock until the call drains, so an earlier write cannot overtake a new one.
        using var cancellationLog = cancellationToken.Register(() => ReportOutcome(CancellationReason()));
        var hideAfterAction = field is not null || (isPaste ? _settings.HidePopupAfterPaste : _settings.HidePopupAfterCopy);
        var waitBeforePublishing = textOnly is not null && isPaste && fromKeyboardTrigger &&
            !OperatingSystem.IsMacOS() && _settings.PermissionAccessibility;
        // A platform can wait for focus on a worker thread. Observe retirement on the UI thread and
        // expose only a one-way flag to that worker. Restoring a clip does not resume a stale gesture.
        var revoked = false;
        _viewModel.Items.CollectionChanged += HistoryChanged;
        _settings.PropertyChanged += PrivacyChanged;
        if (inQueue && sourceQueue is null)
        {
            item.PropertyChanged += StagingChanged;
        }
        try
        {
            if (waitForSecondClick is { } doubleClickInterval)
            {
                await Task.Delay(doubleClickInterval, cancellationToken);
            }

            // Complete the previous clipboard write before starting the next one. Cancellation
            // of a caller cannot roll back a write already submitted to the OS.
            await _clipActionLock.WaitAsync(cancellationToken);
            try
            {
                if (!InputIsCurrent())
                {
                    return default;
                }

                if (waitBeforePublishing && !await WaitForModifiersAsync(cancellationToken))
                {
                    if (InputIsCurrent() && IsPanelOnScreen && IsActive)
                    {
                        _viewModel.ShowToast(
                            message: _l10n["panel.command.releaseModifiers"],
                            actionText: null,
                            action: null,
                            duration: TimeSpan.FromSeconds(4));
                    }
                    return default;
                }
                if (waitBeforePublishing && (!InputIsCurrent() || _hotkeys?.AnyModifierDown == true))
                {
                    return default;
                }

                if (field is not null)
                {
                    if (!await _viewModel.VerifyFieldSourceAsync(field, CollectionStore, cancellationToken))
                    {
                        return new(ClipDispatch.QueueChanged);
                    }
                    if (!InputIsCurrent() || !IsActive || !CanConfirmFieldTarget ||
                        !ReferenceEquals(_pasteTarget, target) || _fieldWindow?.Matches(target) != true)
                    {
                        return default;
                    }
                }
                var requireSelection = field is not null && target is X11PasteTarget;
                using var selection = requireSelection ? X11FieldReceipt.Open() : null;
                if (requireSelection && selection is null)
                {
                    return default;
                }
                if (!CanPublishSource())
                {
                    return default;
                }
                Volatile.Write(ref stage, (int)DiagnosticStage.ClipClipboard);
                var clipboardReceipt = field is not null && _clipboard is AvaloniaClipboardWatcher watcher
                    ? await watcher.SetConfirmedTextAsync(field.Text, cancellationToken, selection)
                    : textOnly is null
                        ? await PutOnClipboardAsync(
                            item: item,
                            action: action,
                            cancellationToken: cancellationToken,
                            canPublish: CanPublishSource)
                        : await _clipboard.SetTextAsync(textOnly, cancellationToken);
                if (clipboardReceipt is not long revision || !InputIsCurrent())
                {
                    return default;
                }

                IPasteTarget? dispatchTarget = field is not null && target is WindowsPasteTarget windowsTarget
                    ? windowsTarget with { RequireFieldFocus = true } : target;
                if (isPaste && _settings.PermissionAccessibility && target is X11PasteTarget x11Target)
                {
                    dispatchTarget = await X11Paste.BindClipboardAsync(x11Target, Clipboard, selection);
                    if (!InputIsCurrent())
                    {
                        return default;
                    }
                }
                if (field is not null)
                {
                    if (!HasCurrentFieldReceipt(dispatchTarget, revision, selection))
                    {
                        return default;
                    }
                }
                else
                {
                    if (!SourceIsCurrent())
                    {
                        // The clipboard accepted the payload. A retired card cannot start another handoff.
                        return new(ClipDispatch.Handled);
                    }
                    _viewModel.MarkUsed(item);
                }
                if (hideAfterAction)
                {
                    HidePanel(preservePendingAction: true, DiagnosticReason.Handoff);
                }

                if (!isPaste || (!_settings.PermissionAccessibility && !OperatingSystem.IsMacOS()))
                {
                    if (hideAfterAction && InputIsCurrent())
                    {
                        _paste.RestoreFocus(target);
                    }
                    reason = DiagnosticReason.Completed;
                    return new(ClipDispatch.Handled);
                }

                // macOS checks the physical modifier flags together with the target. Other
                // platforms use the hook's bookkeeping for global keyboard shortcuts.
                Volatile.Write(ref stage, (int)DiagnosticStage.ClipFocus);
                if (fromKeyboardTrigger && !waitBeforePublishing && !OperatingSystem.IsMacOS())
                {
                    if (!await WaitForModifiersAsync(cancellationToken))
                    {
                        return default;
                    }
                    if (!InputIsCurrent() || !SourceIsCurrent())
                    {
                        return new(ClipDispatch.Handled);
                    }
                }

                // A native event can already have been posted before the UI receives
                // its acknowledgement. Library reads and shutdown must see this entire interval.
                if (consumeFromQueue || field is not null)
                {
                    _queueHandoff = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
                _restoringFocus = true;
                try
                {
                    var result = await _paste.PasteToAsync(
                        target: dispatchTarget,
                        automaticPasteEnabled: _settings.PermissionAccessibility,
                        isCurrent: PasteIsCurrent,
                        cancellationToken: cancellationToken);
                    if (result == PasteResult.Posted)
                    {
                        // The native focus handoff is finished. A disk write must not mask
                        // a subsequent user switch to another application.
                        _restoringFocus = false;
                        cancellationLog.Dispose();
                        limit.CancelAfter(Timeout.InfiniteTimeSpan);
                        reason = DiagnosticReason.Completed;
                        if (field is not null || consumeFromQueue)
                        {
                            Volatile.Write(ref stage, (int)DiagnosticStage.ClipQueueCommit);
                        }
                        if (field is not null)
                        {
                            var completion = await CompletePostedFieldAsync(field);
                            if (completion.Status is ClipDispatch.SaveFailed or ClipDispatch.QueueChanged)
                            {
                                reason = DiagnosticReason.Failed;
                            }
                            return completion;
                        }
                        if (consumeFromQueue && sourceQueue is not null)
                        {
                            // Posting is irreversible. Only change the original definition, even
                            // when the user has hidden the panel or opened another list meanwhile.
                            if (!await _viewModel.ConsumeNamedQueueAsync(sourceQueue, item, CollectionStore))
                            {
                                reason = DiagnosticReason.Failed;
                                if (IsPanelOnScreen && PanelGeneration == panelGeneration && !_viewModel.NamedQueueNeedsReload)
                                {
                                    _viewModel.ShowToast(
                                        message: _l10n["namedQueue.stale"],
                                        actionText: null,
                                        action: null,
                                        duration: TimeSpan.FromSeconds(5));
                                }
                            }
                        }
                        else if (consumeFromQueue)
                        {
                            _viewModel.ConsumeFromQueue(item);
                        }
                        return new(ClipDispatch.Handled);
                    }

                    if ((result is PasteResult.ManualPaste or PasteResult.AccessibilityRequired) && PasteIsCurrent())
                    {
                        if (dispatchTarget is X11PasteTarget { ClipboardOwner: not 0 } boundTarget)
                        {
                            if (!X11Paste.ConfirmManualPaste(boundTarget, hideAfterAction))
                            {
                                return default;
                            }
                        }
                        else if (hideAfterAction)
                        {
                            _paste.RestoreFocus(dispatchTarget);
                        }

                        reason = DiagnosticReason.ManualPaste;

                        if (field is not null)
                        {
                            return new(ClipDispatch.Manual);
                        }
                        if (PasteIsCurrent())
                        {
                            _feedback.Flash(FeedbackKind.Failure, caption: _l10n[result == PasteResult.AccessibilityRequired
                                ? "paste.manual.accessibility"
                                : OperatingSystem.IsMacOS() ? "paste.manual" : "paste.manual.chooseWindow"]);
                        }
                        return new(ClipDispatch.Handled);
                    }

                    // A rejection can also mean the clipboard owner changed. Only offer feedback
                    // for a write that can still be identified and a request that still owns its target.
                    if (result == PasteResult.Rejected && field is null && revision != ClipboardRevision.Unknown &&
                        ReferenceEquals(_pasteTarget, target) && PasteIsCurrent())
                    {
                        _feedback.Flash(FeedbackKind.Failure, caption: _l10n["paste.rejected"]);
                    }

                    return default;

                    // Require both the current input sequence and the clipboard revision before any paste or fallback
                    bool PasteIsCurrent() =>
                        InputIsCurrent() && (!waitBeforePublishing || _hotkeys?.AnyModifierDown != true) &&
                        (field is not null
                            ? HasCurrentFieldReceipt(dispatchTarget, revision, selection)
                            : PasteDispatch.MatchesClipboardRevision(
                                revision, ReadClipboardRevision, requireReceipt: OperatingSystem.IsMacOS()));
                }
                finally
                {
                    _restoringFocus = false;
                    _queueHandoff?.TrySetResult();
                    _queueHandoff = null;
                }
            }
            finally
            {
                _clipActionLock.Release();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            reason = CancellationReason();
            return default;
        }
        catch (Exception exception)
        {
            reason = DiagnosticReason.Failed;
            Debug.WriteLine($"Clip action failed: {exception.GetType().Name}");
            return default;
        }
        finally
        {
            ReportOutcome(reason == DiagnosticReason.Rejected && Stopwatch.GetElapsedTime(operationStarted) >= ClipActionTimeout
                ? DiagnosticReason.TimedOut : reason);
            _viewModel.Items.CollectionChanged -= HistoryChanged;
            _settings.PropertyChanged -= PrivacyChanged;
            if (inQueue && sourceQueue is null)
            {
                item.PropertyChanged -= StagingChanged;
            }
            if (!IsPanelOnScreen && ReferenceEquals(_pasteTarget, target))
            {
                DisposePasteTarget();
            }
            _clipActions.Complete(operation);
        }

        /// <summary>Classifies cancellation without retaining a token source or native failure details.</summary>
        DiagnosticReason CancellationReason() => limit.IsCancellationRequested || Stopwatch.GetElapsedTime(operationStarted) >= ClipActionTimeout
            ? DiagnosticReason.TimedOut : DiagnosticReason.Cancelled;

        /// <summary>Records the terminal stage at most once, even if cancellation beats native completion.</summary>
        void ReportOutcome(DiagnosticReason outcome)
        {
            if (PanelDiagnostics is { } diagnostics && Interlocked.Exchange(ref reported, 1) == 0)
            {
                diagnostics.RecordOperation((DiagnosticStage)Volatile.Read(ref stage), outcome, diagnosticStarted);
            }
        }

        /// <summary>Page changes and reordering are harmless. Removal and a completed bulk reset may retire the source.</summary>
        void HistoryChanged(object? sender, NotifyCollectionChangedEventArgs change)
        {
            if (change.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace or
                NotifyCollectionChangedAction.Reset && !_viewModel.Items.Contains(item))
            {
                Volatile.Write(ref revoked, true);
            }
        }

        /// <summary>Revoke only if a privacy change makes the pending source unavailable.</summary>
        void PrivacyChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName is nameof(AppSettings.ExcludedApps) or nameof(AppSettings.HideExcludedAppHistory) &&
                _settings.HideExcludedAppHistory && _settings.IsAppExcluded(item.SourceApp))
            {
                Volatile.Write(ref revoked, true);
            }
        }

        /// <summary>A later re-add to the default queue cannot grant permission for the earlier paste.</summary>
        void StagingChanged(object? sender, PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(ClipItem.IsQueued) && !item.IsQueued)
            {
                Volatile.Write(ref revoked, true);
            }
        }

        /// <summary>Check live history on the UI thread, including clips displaced from the visible page.</summary>
        bool SourceIsCurrent() => CanUseMarkedItem(item) &&
            (!inQueue || _viewModel.IsQueueSpace && ReferenceEquals(sourceQueue, _viewModel.NamedQueue) &&
                (sourceQueue is null ? item.IsQueued : sourceQueue.ItemIds.Contains(item.Id)));

        /// <summary>Check mutable collections only on the dispatcher before a clipboard write.</summary>
        bool CanPublishSource() => InputIsCurrent() && SourceIsCurrent();

        /// <summary>Reject retired sources, canceled actions and intervening native input even after waiting for focus.</summary>
        bool InputIsCurrent() =>
            !Volatile.Read(ref revoked) && !_viewModel.IsPendingHistoryRemoval(item) &&
            !_clipActionsStopped && !cancellationToken.IsCancellationRequested &&
            Stopwatch.GetElapsedTime(operationStarted) < ClipActionTimeout &&
            _hotkeys?.InputSequence == inputSequence &&
            (field is null || CanConfirmFieldTarget && _viewModel.MatchesFieldRevision(field) && ReferenceEquals(_fieldStep, field)) &&
            (!fromQueue || (_viewModel.IsQueueSpace && ReferenceEquals(sourceQueue, _viewModel.NamedQueue) &&
                !_viewModel.NamedQueueNeedsReload && !_viewModel.NamedQueueBusy));
    }

    /// <summary>
    /// Puts the clip on the clipboard. An image clip goes over as the image itself; its OCR text is
    /// only what the "as plain text" actions ask for, and serves as a fallback if the file is gone.
    /// </summary>
    /// <param name="item">Clip supplying the original data and available plain text</param>
    /// <param name="action">Copy or paste mode that decides whether to prefer the text payload</param>
    /// <param name="cancellationToken">Cancellation for the current clipboard operation</param>
    /// <param name="canPublish">Optional source recheck after reading an image or before writing fallback text</param>
    /// <returns>The revision of the accepted clipboard write, or null when no payload is published</returns>
    private async Task<long?> PutOnClipboardAsync(
        ClipItem item, ClipAction action, CancellationToken cancellationToken = default, Func<bool>? canPublish = null)
    {
        var text = _viewModel.TextForAction(item, action);
        var wantsText = item.Type == ClipItemType.Text ||
                        action is ClipAction.CopyAsPlainText or ClipAction.PasteAsPlainText;

        if (wantsText && !string.IsNullOrEmpty(text))
        {
            return await _clipboard.SetTextAsync(text, cancellationToken);
        }

        if (await TrySetClipboardAsync(item, cancellationToken, canPublish) is long imageRevision)
        {
            return imageRevision;
        }

        if (string.IsNullOrEmpty(text) || canPublish?.Invoke() == false)
        {
            return null;
        }

        return await _clipboard.SetTextAsync(text, cancellationToken);
    }

    /// <summary>
    /// Publishes stored clip data and returns the clipboard revision, or null when the payload is unavailable or the write fails
    /// </summary>
    /// <param name="item">Clip holding text or a backing image path</param>
    /// <param name="cancellationToken">Token for reading and publishing the payload</param>
    /// <param name="canPublish">Optional UI-thread validation after loading an image</param>
    /// <returns>The clipboard revision issued for the accepted payload, or null if it is unavailable or the write fails</returns>
    private async Task<long?> TrySetClipboardAsync(ClipItem item, CancellationToken cancellationToken, Func<bool>? canPublish)
    {
        try
        {
            if (item.Type == ClipItemType.Text)
            {
                return await _clipboard.SetTextAsync(item.Text ?? string.Empty, cancellationToken);
            }

            if (item.ImagePath is not null && File.Exists(item.ImagePath))
            {
                var bytes = await File.ReadAllBytesAsync(item.ImagePath, cancellationToken);
                if (canPublish?.Invoke() != false)
                {
                    return await _clipboard.SetImageAsync(bytes, cancellationToken);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
        return null;
    }

    /// <summary>
    /// Records the Windows activation destination on deactivation so the focus handler can identify a return to the original target
    /// </summary>
    /// <param name="hwnd">Native panel window receiving the message</param>
    /// <param name="message">Windows message identifier</param>
    /// <param name="wParam">Activation flags in the low word for WM_ACTIVATE</param>
    /// <param name="lParam">Window handle receiving activation for the inactive notification</param>
    /// <param name="handled">Native handled flag left unchanged so normal processing continues</param>
    /// <returns>Zero as the callback leaves message handling to the window backend</returns>
    private nint ReadWindowsActivationTarget(nint hwnd, uint message, nint wParam, nint lParam, ref bool handled)
    {
        const uint WM_ACTIVATE = 0x0006;
        const int WA_INACTIVE = 0;
        // GetForegroundWindow can return zero during this transition. WM_ACTIVATE carries the destination.
        if (message == WM_ACTIVATE && (wParam & 0xFFFF) == WA_INACTIVE)
        {
            _activatingWindowsWindow = lParam;
        }
        return 0;
    }

    /// <summary>
    /// Invalidates input when focus leaves and hides the panel or releases its target unless a controlled focus restore is in progress
    /// </summary>
    /// <param name="sender">Panel window that lost activation</param>
    /// <param name="e">Window deactivation notification</param>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        var activatingWindow = _activatingWindowsWindow;
        _activatingWindowsWindow = 0;
        if (!IsPanelOnScreen)
        {
            return;
        }
        if (_panelActivationPending && !AnotherMacAppHasFocus())
        {
            // Some window backends deliver Hide's deactivation just before the new activation.
            var generation = PanelGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation == PanelGeneration && IsPanelOnScreen && !IsActive)
                {
                    HandlePanelFocusLoss(activatingWindow);
                }
            }, DispatcherPriority.Background);
            return;
        }
        HandlePanelFocusLoss(activatingWindow);
    }

    /// <summary>Retires the current panel's input and target after it actually gives up focus.</summary>
    /// <param name="activatingWindow">Native window gaining activation, when supplied, used to recognize a controlled return to the previous Windows target</param>
    private void HandlePanelFocusLoss(nint activatingWindow)
    {
        _searchSession++;
        // An inactive panel can remain visible. Invalidate gestures before handling a later release.
        RevokeActionGestures();
        var returnsToTarget = PlatformPasteService.IsWindowsTargetWindow(_pasteTarget, activatingWindow);
        if (FieldSurface.IsVisible)
        {
            HidePanel(preservePendingAction: false, DiagnosticReason.FocusLost);
            return;
        }
        if (_restoringFocus && (!OperatingSystem.IsWindows() || returnsToTarget))
        {
            return;
        }

        _clipActions.Cancel();
        CloseCommandPalette(restoreFocus: false);
        if (LibraryWindow is not null)
        {
            return;
        }
        if (_settings.HidePopupOnOutsideClick &&
            (Environment.TickCount64 >= _suppressDismissUntil || AnotherMacAppHasFocus()))
        {
            HidePanel(preservePendingAction: false, DiagnosticReason.FocusLost);
            return;
        }

        if (!returnsToTarget)
        {
            DisposePasteTarget();
        }
    }

    /// <summary>A real app switch can happen before the tray menu's dismissal guard expires.</summary>
    /// <returns>Whether a different process is known to be frontmost while the panel has a native macOS window</returns>
    private bool AnotherMacAppHasFocus()
    {
        if (!OperatingSystem.IsMacOS() || TryGetPlatformHandle() is not { HandleDescriptor: "NSWindow" })
        {
            return false;
        }

        var foreground = MacPasteTarget.GetFrontmostProcessId();
        return foreground > 0 && foreground != Environment.ProcessId;
    }

    /// <summary>
    /// Checks global pointer input against the dismissal guard on the UI thread and hides the panel on a true outside click
    /// </summary>
    /// <param name="screenX">Horizontal coordinate in desktop pixels</param>
    /// <param name="screenY">Vertical coordinate in desktop pixels</param>
    private void OnGlobalMousePressed(int screenX, int screenY)
    {
        var generation = PanelGeneration;
        // The native hook raises this on its own thread; Avalonia properties belong to the UI.
        // A native press in a popup can reach the dispatcher after the popup has closed.
        // Sample its ownership here as well, without reading any Avalonia property on the hook thread.
        if (!_settings.HidePopupOnOutsideClick || _panelMenu is not null)
        {
            return;
        }
        if (Environment.TickCount64 < Volatile.Read(ref _suppressDismissUntil))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (generation != PanelGeneration || !IsPanelOnScreen)
            {
                return;
            }
            // A flyout and its source submenu can extend outside the panel. Let the
            // popup handle light dismissal so its own pointer release can reach the item.
            if (!_settings.HidePopupOnOutsideClick || _panelMenu?.IsOpen == true || LibraryWindow is not null)
            {
                return;
            }
            if (Environment.TickCount64 < _suppressDismissUntil)
            {
                return;
            }
            if (!IsScreenPointInsidePanel(screenX, screenY))
            {
                HidePanel(preservePendingAction: false, DiagnosticReason.OutsideClick);
            }
        });
    }

    /// <summary>
    /// Tests native desktop coordinates against the window bounds using the platform display scale
    /// </summary>
    /// <param name="screenX">Horizontal pointer coordinate in desktop pixels</param>
    /// <param name="screenY">Vertical pointer coordinate in desktop pixels</param>
    /// <returns>Whether the native point is inside the current panel rectangle</returns>
    private bool IsScreenPointInsidePanel(int screenX, int screenY)
    {
        var scale = OperatingSystem.IsMacOS() ? 1 : Math.Max(RenderScaling, 0.5);
        var w = Math.Max(1, (int)Math.Ceiling(Bounds.Width * scale));
        var h = Math.Max(1, (int)Math.Ceiling(Bounds.Height * scale));
        // Small inset so clicks on the outer edge of the transparent window still count as outside.
        var rect = new PixelRect(
            x: Position.X,
            y: Position.Y,
            width: w,
            height: h);
        return rect.Contains(new PixelPoint(screenX, screenY));
    }

    private readonly HashSet<PhysicalKey> _heldEnterKeys = [];
    private long _localEnter;
    private bool _spaceHeld;

    /// <summary>
    /// Marks Enter as released so the next key-down starts a distinct press
    /// </summary>
    /// <param name="sender">Panel receiving the tunneled input event</param>
    /// <param name="e">Key release and its routing state</param>
    private void Window_KeyUp(object? sender, KeyEventArgs e)
    {
        var enter = PhysicalEnter(e);
        _heldEnterKeys.Remove(enter);
        _libraryEnterKeys.Remove(enter);
        if (FieldSurface.IsVisible)
        {
            ReleaseFieldEnter(enter, e);
        }
        if (e.Key == Key.Space)
        {
            _spaceHeld = false;
        }
        _heldPanelShortcuts.Remove(e.Key);
    }

    /// <summary>
    /// Routes panel shortcuts and card navigation, and waits for current search results or a matching native receipt before accepting Enter
    /// </summary>
    /// <param name="sender">Panel receiving the tunneled key event</param>
    /// <param name="e">Key, focused input source, modifiers, and handled state</param>
    private async void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!IsPanelOnScreen || !IsActive || LibraryWindow is not null)
        {
            return;
        }
        var enterKey = PhysicalEnter(e);
        var enterPressed = enterKey != PhysicalKey.None;
        var firstEnter = enterPressed && _heldEnterKeys.Add(enterKey);
        // Space can start on another control or before a hide/show. If the release
        // was lost, require a fresh press rather than redeeming a repeat as a paste.
        if (e.Key == Key.Space)
        {
            if (_spaceHeld && FocusManager?.GetFocusedElement() is PanelActionButton)
            {
                e.Handled = true;
                return;
            }
            _spaceHeld = true;
        }
        if (e.Key is not (Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) && (!enterPressed || firstEnter))
        {
            _searchSession++;
        }

        // Count every local Enter, including keys owned by editors and buttons. A later
        // command must not consume an earlier press still in flight on the hook thread.
        if (firstEnter)
        {
            _localEnter++;
        }
        if (FieldSurface.IsVisible)
        {
            HandleFieldKey(e, enterKey, firstEnter);
            return;
        }
        if (_panelMenu?.IsOpen == true || e.Source is MenuItem)
        {
            if (e.Key == Key.Escape && e.Source is Control source && source is not MenuItem &&
                ReferenceEquals(GetTopLevel(source), this))
            {
                _panelMenu?.Hide();
                e.Handled = true;
            }
            return;
        }

        var focused = FocusManager?.GetFocusedElement();
        if (e.Key == Key.ImeProcessed || IsTextComposing(focused as TextBox))
        {
            return;
        }

        if (CommandPalette.IsVisible)
        {
            await RouteCommandPaletteKeyAsync(e, firstEnter);
            return;
        }

        // The title editor owns its keys, including modified Enter and caret movement.
        if (focused is TextBox && !ReferenceEquals(focused, SearchBox))
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (_combined.Count > 0)
            {
                ClearCombination();
            }
            else
            {
                DismissPanel();
            }
            e.Handled = true;
            return;
        }
        if (enterPressed && focused is CardSelectionButton select)
        {
            e.Handled = true;
            if (firstEnter && e.KeyModifiers == KeyModifiers.None)
            {
                CardSelection_Click(select, e);
            }
            return;
        }
        if (enterPressed && focused is PanelActionButton action)
        {
            // A plain Enter invokes this button. Modified Enter keeps the same meaning as in the list.
            e.Handled = true;
            if (firstEnter && action == PaletteShortcutHint && !_viewModel.HasToast)
            {
                var shortcutCommand = e.KeyModifiers == KeyModifiers.None ? PanelCommand.OpenPalette : FindPanelShortcut(e)?.Command;
                if (shortcutCommand.HasValue)
                {
                    await ExecuteEnterCommandAsync(shortcutCommand.Value);
                }
            }
            else if (firstEnter && CanInvokeAction(action))
            {
                var command = e.KeyModifiers == KeyModifiers.None ? ActionCommand(action) : FindPanelShortcut(e)?.Command;
                if (command.HasValue)
                {
                    await ExecuteEnterCommandAsync(command.Value, _barTarget.Item, _barTarget);
                }
            }
            return;
        }
        // Other buttons own their Enter gesture.
        if (enterPressed && focused is Button)
        {
            return;
        }

        if (FindPanelShortcut(e) is { } shortcut)
        {
            e.Handled = true;
            if (enterPressed)
            {
                if (firstEnter)
                {
                    await ExecuteEnterCommandAsync(shortcut.Command);
                }
            }
            else if (_heldPanelShortcuts.Add(e.Key))
            {
                await ExecutePanelCommandAsync(shortcut.Command, _viewModel.SelectedOrFirst());
            }
            return;
        }
        if (HandlePanelShortcut(e))
        {
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        if (focused is Button and not PanelActionButton ||
            (ReferenceEquals(focused, SearchBox) && (_editingSearch || !string.IsNullOrEmpty(SearchBox.Text)) &&
                e.Key is Key.Left or Key.Right or Key.Home or Key.End))
        {
            return;
        }

        if (_viewModel.IsSearching || e.Key is not (Key.Left or Key.Up or Key.Right or Key.Down or Key.Home or Key.End))
        {
            return;
        }
        if (focused is PanelActionButton)
        {
            _editingSearch = false;
            SearchBox.Focus();
        }
        var previousSelection = _viewModel.SelectedClip;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Up:
                _viewModel.MoveSelection(-1);
                break;
            case Key.Right:
            case Key.Down:
                _viewModel.MoveSelection(1);
                break;
            case Key.Home:
                _viewModel.SelectFirst();
                break;
            case Key.End:
                _viewModel.SelectLastInFilter();
                break;
            default:
                return;
        }

        e.Handled = true;
        ScrollSelectedIntoView();
        AnimatePanelSelection(previousSelection);
    }

    /// <summary>Keeps the keyboard-selected card visible — arrow-key navigation is useless if the
    /// selection can silently scroll off either edge of the strip.</summary>
    private void ScrollSelectedIntoView()
    {
        // Moving an item before the realized range invalidates Avalonia's start coordinate.
        // ScrollIntoView can arrange with that stale coordinate while waiting for a viewport
        // change. Finish the pending measure first, then resolve selection against the new list.
        if (ClipsList.ItemsPanelRoot is { IsMeasureValid: false })
        {
            UpdateLayout();
        }
        var index = _viewModel.SelectedIndex();
        if (index < 0)
        {
            return;
        }

        // Home and End have exact destinations. ScrollIntoView on an unrealized item
        // would force several synchronous layout passes to estimate the same position.
        if (index == 0)
        {
            ClipsScroll.Offset = default;
        }
        else if (index == _viewModel.FilteredItems.Count - 1)
        {
            ClipsScroll.Offset = _clipsVertical == true
                ? new Vector(0, Math.Max(0, ClipsScroll.Extent.Height - ClipsScroll.Viewport.Height))
                : new Vector(Math.Max(0, ClipsScroll.Extent.Width - ClipsScroll.Viewport.Width), 0);
        }
        else
        {
            ClipsList.ScrollIntoView(index);
        }
    }

    /// <summary>
    /// Hides the card strip before opening settings through the supplied callback
    /// </summary>
    /// <param name="sender">Settings button raising the event</param>
    /// <param name="e">Routed click event</param>
    private void Settings_Click(object? sender, RoutedEventArgs e)
    {
        HidePanel();
        _openSettings();
    }

    private (Control Card, IPointer Pointer, ClipItem Item, int SearchSession, int ClickCount, bool ReplacesDeferredPaste)? _cardPress;
    private ClipItem? _lastActivated;
    private IPointer? _rejectedFirstPress;
    private Task? _deferredSingleClick;

    /// <summary>
    /// Records the pressed pointer and clip together and revokes an armed first paste when a matching second click begins
    /// </summary>
    /// <param name="sender">Card control receiving the pointer press</param>
    /// <param name="e">Pointer identity, click count, and buttons at press time</param>
    private void Card_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { Tag: ClipItem item } control ||
            e.GetCurrentPoint(control).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        ResetCardPress();
        // Avalonia counts presses, including gestures rejected on release. Only an aborted
        // first press can restart a pair. A completed queue paste must never arm the next card.
        var clickCount = e.ClickCount == 2 && ReferenceEquals(e.Pointer, _rejectedFirstPress) ? 1 : e.ClickCount;
        _rejectedFirstPress = null;
        var replacesDeferredPaste = clickCount == 2 && ReferenceEquals(item, _lastActivated) &&
                                    _deferredSingleClick is { IsCompleted: false };
        if (replacesDeferredPaste)
        {
            _clipActions.Cancel();
        }

        _cardPress = (control, e.Pointer, item, _searchSession, clickCount, replacesDeferredPaste);
        control.Classes.Add("pressed");
    }

    /// <summary>
    /// Removes pressed styling and discards the identity of the armed gesture
    /// </summary>
    private void ResetCardPress()
    {
        if (_cardPress is { } press)
        {
            press.Card.Classes.Remove("pressed");
            _rejectedFirstPress = press.ClickCount == 1 ? press.Pointer : null;
            _cardPress = null;
        }
    }

    /// <summary>
    /// Disarms a click when the captured pointer is lost on the original card
    /// </summary>
    /// <param name="sender">Card reporting capture loss</param>
    /// <param name="e">Pointer capture loss notification</param>
    private void Card_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_cardPress is { } press && ReferenceEquals(press.Card, sender))
        {
            ResetCardPress();
        }
    }

    /// <summary>
    /// Accepts release only on the same live card and chooses mark, restore, or the configured click action
    /// </summary>
    /// <param name="sender">Card that received the release</param>
    /// <param name="e">Released pointer, location, and keyboard modifiers</param>
    private void Card_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_cardPress is not { } press || !ReferenceEquals(press.Card, sender) ||
            !ReferenceEquals(e.Pointer, press.Pointer) || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        ResetCardPress();
        var card = press.Card;
        var position = e.GetPosition(card);
        if (!IsPanelOnScreen || !IsActive || !new Rect(card.Bounds.Size).Contains(position) ||
            card.Tag is not ClipItem { IsEditing: false } item)
        {
            return;
        }

        e.Handled = true;
        // A virtualized card may now hold a different clip than it did at press time
        if (_viewModel.IsSearching || press.SearchSession != _searchSession || !ReferenceEquals(item, press.Item))
        {
            return;
        }
        // Moving a press from the card body onto a nested command must not paste on release.
        if (card.InputHitTest(position) is Visual hit &&
            (hit is Button or TextBox || hit.FindAncestorOfType<Button>() is not null ||
                hit.FindAncestorOfType<TextBox>() is not null))
        {
            return;
        }
        _rejectedFirstPress = null;
        if (_combined.Count > 0 || (e.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
        {
            ToggleCombination(item);
            return;
        }
        if (_viewModel.Space == PanelSpace.Trash)
        {
            if (ReferenceEquals(item, press.Item))
            {
                _viewModel.RestoreCommand.Execute(item);
            }
            return;
        }

        var (action, waitForDoubleClick) = PasteCardAction.Resolve(
            pressed: press.Item,
            released: item,
            previous: _lastActivated,
            clickCount: press.ClickCount,
            doubleClickEnabled: _settings.DoubleClickEnabled,
            doubleClickAction: _settings.DoubleClickAction,
            replacesDeferredPaste: press.ReplacesDeferredPaste);
        if (action is null)
        {
            return;
        }

        _lastActivated = item;
        if (waitForDoubleClick)
        {
            // Reserve a single paste for the whole gesture when a double click selects a
            // different paste format. The normal single-click mode stays immediate.
            var interval = PlatformSettings?.GetDoubleTapTime(e.Pointer.Type) ?? TimeSpan.FromMilliseconds(500);
            _deferredSingleClick = ApplyClipActionAsync(item, action.Value, waitForSecondClick: interval);
        }
        else
        {
            _deferredSingleClick = null;
            _ = ApplyClipActionAsync(item, action.Value);
        }
    }

    /// <summary>
    /// Toggles the clip's pinned state and prevents the nested button click from becoming a card action
    /// </summary>
    /// <param name="sender">Pin control tagged with the clip</param>
    /// <param name="e">Routed click event</param>
    private async void Pin_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { Tag: ClipItem item })
        {
            await ExecutePanelCommandAsync(PanelCommand.TogglePin, item);
        }
    }

    /// <summary>Crop in source pixels without a UI-bound render target.</summary>
    /// <param name="png">Encoded source image to decode before cropping</param>
    /// <param name="region">Crop rectangle in source-image pixels</param>
    /// <returns>The encoded PNG of the requested crop</returns>
    internal static byte[] CropToPng(byte[] png, PixelRect region)
    {
        using var source = SKBitmap.Decode(png) ?? throw new InvalidDataException("Invalid image.");
        using var crop = new SKBitmap();
        if (!source.ExtractSubset(crop, new SKRectI(
            left: region.X,
            top: region.Y,
            right: region.Right,
            bottom: region.Bottom)))
        {
            throw new InvalidDataException("Invalid selection.");
        }
        using var encoded = crop.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidDataException("Could not encode the selection.");
        return encoded.ToArray();
    }

    /// <summary>
    /// Hides the panel and opens the full-size window while preserving copy and OCR callbacks for the original clip
    /// </summary>
    /// <param name="sender">Viewer control tagged with the image clip</param>
    /// <param name="e">Routed click event</param>
    private void View_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Control { Tag: ClipItem item })
        {
            return;
        }

        OpenImageViewer(item);
    }

    /// <summary>Opens a full-size image from its card or from the current panel selection.</summary>
    private void OpenImageViewer(ClipItem item)
    {
        // The viewer is a window of its own, so the panel steps aside — leaving it up would put
        // a topmost strip across the picture the user just asked to look at.
        HidePanel();

        ImageViewerWindow? viewer = null;
        viewer = new ImageViewerWindow(
            item: item,
            l10n: _l10n,
            copy: CopyPictureAsync,
            recognize: clip => StartRegionOcrAsync(clip, viewer))
        {
            SaveFeedback = _feedback
        };
        viewer.Show();
        viewer.Activate();
    }

    /// <summary>Copy from the viewer: clipboard only. The panel-side copy also hands focus back
    /// to the app the user came from, which would yank the viewer out from under them.</summary>
    /// <param name="item">Image clip currently shown by the full-size viewer</param>
    private async Task CopyPictureAsync(ClipItem item)
    {
        if (await PutOnClipboardAsync(item, ClipAction.Copy) is not null)
        {
            _viewModel.MarkUsed(item);
            _feedback.Flash(FeedbackKind.Success);
        }
    }

    /// <summary>
    /// Starts inline title editing for the tagged card and consumes the button event
    /// </summary>
    /// <param name="sender">Rename control tagged with the clip</param>
    /// <param name="e">Routed click event</param>
    private void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: ClipItem item })
        {
            BeginRename(item);
        }
        e.Handled = true;
    }

    /// <summary>
    /// Executes the active delete command for the tagged clip and consumes the nested click
    /// </summary>
    /// <param name="sender">Delete control tagged with the clip</param>
    /// <param name="e">Routed click event</param>
    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (LibraryWindow is not null || _queueHandoff is not null || sender is not Control { Tag: ClipItem item })
        {
            return;
        }

        if (_viewModel.IsNamedQueueSpace)
        {
            await _viewModel.RemoveNamedQueueMemberAsync(item, CollectionStore);
            return;
        }
        if (!_viewModel.HasActiveCollection)
        {
            _viewModel.DeleteCommand.Execute(item);
            return;
        }

        var session = _searchSession;
        if (!await _viewModel.RemoveCollectionMemberAsync(item, CollectionStore) &&
            session == _searchSession && IsPanelOnScreen)
        {
            _viewModel.ShowToast(
                message: _l10n["clipList.saveError"],
                actionText: null,
                action: null,
                duration: TimeSpan.FromSeconds(4));
        }
    }

    /// <summary>
    /// Toggles queue membership for the tagged clip and consumes the nested click
    /// </summary>
    /// <param name="sender">Queue control tagged with the clip</param>
    /// <param name="e">Routed click event</param>
    private async void Queue_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { Tag: ClipItem item })
        {
            await ExecutePanelCommandAsync(PanelCommand.ToggleQueue, item);
        }
    }

    /// <summary>
    /// Commits an inline title on Enter or cancels it on Escape and returns keyboard focus to search
    /// </summary>
    /// <param name="sender">Title editor holding the clip being renamed</param>
    /// <param name="e">Key and routed input state</param>
    private void TitleEditor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: ClipItem item } editor || IsTextComposing(editor))
        {
            return;
        }

        if (e.Key == Key.Enter)
        {
            item.CommitEdit();
            SearchBox.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.CancelEdit();
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    /// <summary>
    /// Commits the pending title when the editor loses focus
    /// </summary>
    /// <param name="sender">Title editor whose data context identifies the clip</param>
    /// <param name="e">Editor focus loss notification</param>
    private void TitleEditor_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ClipItem item })
        {
            item.CommitEdit();
        }
    }
}
