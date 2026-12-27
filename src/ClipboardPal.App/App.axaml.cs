using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace ClipboardPal;

public partial class App : Application
{
    private ServiceProvider? _services;
    private MainWindow? _mainWindow;
    private SettingsWindow? _settingsWindow;
    private DiagnosticsWindow? _diagnosticsWindow;
    private readonly AppDiagnostics _diagnostics = new();
    private MainViewModel? _viewModel;
    private IGlobalHotkeyService? _hotkeys;
    private IClipboardWatcher? _clipboard;
    private IHotEdgeService? _hotEdge;
    private ILocalizationService? _l10n;
    private SettingsService? _settingsService;
    private ProfileRecovery? _recovery;
    private TrayFeedbackService? _trayFeedback;
    private bool _shutdownStarted;
    private bool _shutdownComplete;
    private ScreenshotOverlayWindow? _activeScreenshot;
    private readonly LastCaptureSelection _lastCaptureSelection = new();
    private bool _restartScreenshot;
    private DesktopActivation? _activation;
    private readonly HistoryTransferLifetime _historyTransfers = new();

    /// <summary>Shares the motion preference with visual hosts, including overlays outside the main window.</summary>
    internal static readonly StyledProperty<bool> ReduceMotionProperty =
        AvaloniaProperty.Register<App, bool>(nameof(ReduceMotion));

    internal bool ReduceMotion
    {
        get => GetValue(ReduceMotionProperty);
        set => SetValue(ReduceMotionProperty, value);
    }

    /// <summary>
    /// Localization key carried by a tray menu item. Labels used to be assigned by position,
    /// but <see cref="NativeMenuItemSeparator"/> derives from <see cref="NativeMenuItem"/>, so
    /// separators counted as items and shifted every caption by one — the entry reading "Quit"
    /// was really "Clear history". An explicit key cannot drift.
    /// </summary>
    public static readonly AttachedProperty<string?> MenuKeyProperty =
        AvaloniaProperty.RegisterAttached<App, NativeMenuItem, string?>("MenuKey");

    /// <summary>Reads the localization key attached to a tray command.</summary>
    /// <param name="item">Tray menu item whose label is being localized</param>
    /// <returns>Attached localization key, or null if none is set</returns>
    public static string? GetMenuKey(NativeMenuItem item) => item.GetValue(MenuKeyProperty);

    /// <summary>Associates a tray command with its label independently of menu order.</summary>
    /// <param name="item">Tray menu item whose label is being localized</param>
    /// <param name="value">Localization key to attach, or null to clear it</param>
    public static void SetMenuKey(NativeMenuItem item, string? value) => item.SetValue(MenuKeyProperty, value);

    /// <summary>Loads application resources, compiled styles and the desktop tray.</summary>
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Binds the app lifetime to settings, capture services, desktop triggers and shutdown.</summary>
    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        StartDesktop(services.BuildServiceProvider());
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Resolves the profile before constructing any of the services that can observe or expire clips.</summary>
    /// <param name="services">Built service provider that supplies the desktop profile and platform services</param>
    internal void StartDesktop(ServiceProvider services)
    {
        _services = services;
        _settingsService = _services.GetRequiredService<SettingsService>();
        _l10n = _services.GetRequiredService<ILocalizationService>();
        if (_settingsService.IsReadOnly)
        {
            // Opening the history with defaults can expire data and disregard the user's exclusions.
            _recovery = new ProfileRecovery(_l10n, () => _ = QuitAsync(askConfirm: false));
            if (TrayIcon.GetIcons(this) is { Count: > 0 } recoveryIcons)
            {
                _recovery.Attach(recoveryIcons[0]);
            }
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime recoveryDesktop)
            {
                Program.WriteLaunchResult(new ActivationReply(ActivationResult.ProfileUnavailable)
                    .Describe(DesktopCommand.Background));
                AttachDesktopCommands(recoveryDesktop);
            }
            return;
        }
        _l10n.SetLanguage(_settingsService.Settings.Language);
        _l10n.LanguageChanged += ApplyTrayLocalization;
        RelativeTimeConverter.Localize = key => _l10n[key];
        ClipItem.Localize = key => _l10n[key];
        ReduceMotion = _settingsService.Settings.ReducePanelMotion;
        ApplyTheme(_settingsService.Settings.Theme);
        ApplyTrayLocalization();

        _settingsService.Settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(AppSettings.ScreenshotHotkeyEnabled) or nameof(AppSettings.Hotkey)
                or nameof(AppSettings.ScreenshotHotkey))
            {
                UpdateHotkeyHealth();
            }
            if (e.PropertyName is nameof(AppSettings.ClipboardMonitoringEnabled) or nameof(AppSettings.PermissionClipboardRead))
            {
                ApplyTrayLocalization();
            }
            if (e.PropertyName == nameof(AppSettings.Theme))
            {
                ApplyTheme(_settingsService.Settings.Theme);
            }
            if (e.PropertyName == nameof(AppSettings.ReducePanelMotion))
            {
                ReduceMotion = _settingsService.Settings.ReducePanelMotion;
                RefreshTrayTheme();
            }
            if (e.PropertyName == nameof(AppSettings.Language))
            {
                _l10n.SetLanguage(_settingsService.Settings.Language);
            }
            if (e.PropertyName == nameof(AppSettings.ShowTrayIcon))
            {
                _trayFeedback?.SetVisible(_activeScreenshot?.IsRecording == true || _settingsService.Settings.ShowTrayIcon);
            }
        };

        _viewModel = _services.GetRequiredService<MainViewModel>();
        _diagnostics.SetHistorySource(_services.GetRequiredService<HistoryStore>().GetPersistenceDiagnostics);
        _clipboard = _services.GetRequiredService<IClipboardWatcher>();
        _hotkeys = _services.GetRequiredService<IGlobalHotkeyService>();
        _diagnostics.Start(ClipThumbnail.RefreshMemoryBudget);
        UpdateHotkeyHealth();
        if (_hotkeys is SharpHookHotkeyService hook)
        {
            hook.HookStopped += UpdateHotkeyHealth;
        }
        _hotEdge = _services.GetRequiredService<IHotEdgeService>();
        _trayFeedback = _services.GetRequiredService<TrayFeedbackService>();

        if (TrayIcon.GetIcons(this) is { Count: > 0 } icons)
        {
            _trayFeedback.Attach(icons[0]);
            if (icons[0].Menu is { } menu)
            {
                // Some platform exporters never request a refresh before opening the menu.
                menu.NeedsUpdate += RefreshTrayStatus;
                _settingsService.Settings.Privacy.Paused += ApplyTrayLocalization;
                _settingsService.Settings.Privacy.Resumed += ApplyTrayLocalization;
            }
            ActualThemeVariantChanged += OnThemeChanged;
            RefreshTrayTheme();
            _trayFeedback.SetVisible(_settingsService.Settings.ShowTrayIcon);
            ApplyTrayLocalization();
        }

        _clipboard.ItemCaptured += item =>
        {
            var privacy = _settingsService.Settings.Privacy;
            var generation = privacy.CaptureGeneration;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_shutdownStarted && generation is { } id && privacy.TryPublish(id, () => _viewModel.AddCaptured(item)))
                {
                    return;
                }
                HistoryStore.DeleteImage(item);
            });
        };

        // The global hook posts these callbacks to the UI with their original panel session.
        _hotkeys.HotkeyPressed += () => TogglePanelUnlessCapturing(DiagnosticReason.Hotkey);

        _hotkeys.ScreenshotHotkeyPressed += () => _ = StartScreenshotAsync();

        _hotkeys.QuickModeCycle += () =>
        {
            if (_mainWindow is { IsPanelOnScreen: true } panel)
            {
                panel.CycleOrReactivate();
            }
        };

        _hotkeys.QuickModeCommit += () =>
        {
            if (_viewModel.QuickModeCurrent() is { } item)
            {
                _mainWindow?.CommitClip(item);
            }
            _viewModel.QuickModeReset();
        };

        _hotEdge.EdgeTriggered += () =>
            PostPanelInput(() => HandleLaunch(DesktopCommand.Panel, DiagnosticReason.DesktopEdge));

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainWindow = new MainWindow(
                viewModel: _viewModel,
                settings: _settingsService.Settings,
                clipboard: _clipboard,
                hotkeys: _hotkeys,
                paste: _services.GetRequiredService<IPasteService>(),
                openSettings: OpenSettingsWindow,
                regionOcr: _services.GetRequiredService<RegionOcrService>(),
                l10n: _l10n,
                feedback: _services.GetRequiredService<IFeedbackOverlay>()) { PanelDiagnostics = _diagnostics };

            desktop.MainWindow = _mainWindow;
            if (_hotEdge is HotEdgeService hotEdge)
            {
                var panel = _mainWindow;
                hotEdge.TrackPanelSession(() => panel.PanelGeneration);
            }
            _mainWindow.AttachHotkeys(_hotkeys);
            AttachDesktopCommands(desktop);
        }
    }

    /// <summary>Keeps status, explicit requests and shutdown available even if settings cannot be read.</summary>
    /// <param name="desktop">Desktop lifetime that supplies launch arguments and shutdown notifications</param>
    private void AttachDesktopCommands(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var command = DesktopLaunch.Parse(desktop.Args ?? []);
        if (command != DesktopCommand.Background)
        {
            Dispatcher.UIThread.Post(() => HandleLaunch(command, DiagnosticReason.Terminal), DispatcherPriority.Background);
        }
        else
        {
            _diagnostics.RecordOperation(DiagnosticStage.DesktopStartup, DiagnosticReason.Background);
        }
        _activation = new DesktopActivation(DesktopLaunch.PipeName(DesktopLaunch.CurrentProfileKey),
            DispatchLaunchAsync);

        desktop.ShutdownRequested += (_, e) =>
        {
            // A second OS quit can arrive while a history flush is still using the dispatcher.
            e.Cancel = !_shutdownComplete;
            if (!_shutdownStarted)
            {
                Dispatcher.UIThread.Post(() => _ = QuitAsync(askConfirm: false));
            }
        };
    }

    /// <summary>Use the same UI entry points for the initial launch and an explicit command to a running copy.</summary>
    /// <param name="command">Command from the initial or secondary launcher</param>
    /// <returns>Command disposition and any desktop state requested by the caller</returns>
    internal ActivationReply HandleLaunch(DesktopCommand command) => HandleLaunch(command, DiagnosticReason.Terminal);

    private bool CaptureSessionBlocksWindows => _activeScreenshot is not null || _restartScreenshot;

    /// <summary>Dispatches a command while preserving the source of a request to show the panel.</summary>
    /// <param name="command">Desktop command to dispatch</param>
    /// <param name="reason">Diagnostic source of a request to show the panel</param>
    /// <returns>Command disposition and any requested desktop state, with an unconfirmed reply if settings fail to open</returns>
    private ActivationReply HandleLaunch(DesktopCommand command, DiagnosticReason reason)
    {
        if (!_shutdownStarted && _recovery is not null)
        {
            return _recovery.Handle(command);
        }
        if (_shutdownStarted || _mainWindow is null || _settingsService is null)
        {
            return new(ActivationResult.Stopping);
        }
        var settings = _settingsService.Settings;
        var state = (_mainWindow.IsPanelOnScreen ? DesktopState.Panel : 0)
                    | (_mainWindow.IsPanelOnScreen && _mainWindow.IsActive ? DesktopState.PanelActive : 0)
                    | (_settingsWindow?.IsVisible == true ? DesktopState.Settings : 0)
                    | (CaptureSessionBlocksWindows ? DesktopState.Capture : 0)
                    | (_hotkeys?.IsInstalled == true ? DesktopState.Hook : 0)
                    | (settings.ScreenshotHotkeyEnabled ? DesktopState.ScreenshotEnabled : 0)
                    | (settings.ClipboardMonitoringEnabled ? DesktopState.MonitoringEnabled : 0)
                    | (settings.Privacy.IsPaused ? DesktopState.Paused : 0);
        var result = DesktopLaunch.Dispatch(
            command: command,
            state: state,
            stopping: _shutdownStarted,
            showPanel: () => _mainWindow.ShowPanel(reason),
            showSettings: OpenSettingsWindow,
            startCapture: () => _ = StartScreenshotAsync());
        if (result.Result == ActivationResult.Accepted && command == DesktopCommand.Settings &&
            _settingsWindow?.IsVisible != true)
        {
            return default;
        }
        return result;
    }

    /// <summary>Registers shared services once and creates a fresh editor model for each settings window.</summary>
    /// <param name="services">Collection that receives the singleton services and transient editor model</param>
    private void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IUpdateService>(sp => new GitHubUpdateService(
            sp.GetRequiredService<HistoryStore>(),
            () => Dispatcher.UIThread.InvokeAsync(() => QuitAsync(askConfirm: false))));
        services.AddSingleton<IUiDispatcher>(_ => new AvaloniaUiDispatcher(Dispatcher.UIThread));
        services.AddSingleton<HistoryStore>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton(sp => sp.GetRequiredService<SettingsService>().Settings);
        services.AddSingleton<ClipQueueService>();
        services.AddSingleton<ILinkPreviewService, LinkPreviewService>();
        services.AddSingleton<ILocalizationService, LocalizationService>();
        services.AddSingleton<ISoundService, SoundService>();
        services.AddSingleton<TrayFeedbackService>();
        services.AddSingleton<ITrayFeedbackService>(sp => sp.GetRequiredService<TrayFeedbackService>());
        services.AddSingleton<IOcrService>(sp => new PlatformOcrService(sp.GetRequiredService<ILocalizationService>())
        {
            RecordOutcome = _diagnostics.RecordOcrOutcome
        });
        services.AddSingleton<IHotEdgeService, HotEdgeService>();
        services.AddSingleton<IFeedbackOverlay, FeedbackOverlayService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<IForegroundAppService, ProcessForegroundAppService>();
        services.AddSingleton<IPasteService, PlatformPasteService>();
        services.AddSingleton<IAutostartService, PlatformAutostartService>();
        services.AddSingleton<IClipboardWatcher, AvaloniaClipboardWatcher>();
        services.AddSingleton<RegionOcrService>();
        services.AddSingleton<IScreenCaptureService, PlatformScreenCaptureService>();
        services.AddSingleton<ScreenshotCaptureService>();
        services.AddSingleton<SharpHookHotkeyService>();
        services.AddSingleton<IGlobalHotkeyService>(sp => sp.GetRequiredService<SharpHookHotkeyService>());
        services.AddSingleton<IPointerTracker>(sp => sp.GetRequiredService<SharpHookHotkeyService>());
        services.AddTransient<SettingsViewModel>();
    }

    public static ThemeVariant NewYearTheme { get; } = new("NewYear", ThemeVariant.Dark);
    public static ThemeVariant DuskTheme { get; } = new("Dusk", ThemeVariant.Dark);
    public static ThemeVariant GraphiteTheme { get; } = new("Graphite", ThemeVariant.Dark);
    public static ThemeVariant NordicTheme { get; } = new("Nordic", ThemeVariant.Light);
    public static ThemeVariant AuroraTheme { get; } = new("Aurora", ThemeVariant.Dark);
    public static ThemeVariant ForestTheme { get; } = new("Forest", ThemeVariant.Dark);
    public static ThemeVariant PaperTheme { get; } = new("Paper", ThemeVariant.Light);
    public static ThemeVariant MidnightTheme { get; } = new("Midnight", ThemeVariant.Dark);
    public static ThemeVariant AutumnTheme { get; } = new("Autumn", ThemeVariant.Dark);

    /// <summary>Follows operating system changes when the user selected the system appearance.</summary>
    /// <param name="sender">Application whose effective theme changed</param>
    /// <param name="args">Theme-change notification</param>
    private void OnThemeChanged(object? sender, EventArgs args) => RefreshTrayTheme();

    /// <summary>Updates the native tray independently of any visible application window.</summary>
    private void RefreshTrayTheme() => _trayFeedback?.SetTheme(ActualThemeVariant, ReduceMotion);

    /// <summary>Applies an explicit palette or follows the operating system theme.</summary>
    /// <param name="theme">Selected palette, or the system option to follow the desktop appearance</param>
    public void ApplyTheme(ThemeKind theme) =>
        RequestedThemeVariant = theme switch
        {
            ThemeKind.Light => ThemeVariant.Light,
            ThemeKind.Dark => ThemeVariant.Dark,
            ThemeKind.NewYear => NewYearTheme,
            ThemeKind.Dusk => DuskTheme,
            ThemeKind.Graphite => GraphiteTheme,
            ThemeKind.Nordic => NordicTheme,
            ThemeKind.Aurora => AuroraTheme,
            ThemeKind.Forest => ForestTheme,
            ThemeKind.Paper => PaperTheme,
            ThemeKind.Midnight => MidnightTheme,
            ThemeKind.Autumn => AutumnTheme,
            _ => ThemeVariant.Default
        };

    /// <summary>Refreshes tray command labels on the UI thread after a language change.</summary>
    private void ApplyTrayLocalization()
    {
        // Native menu items must be updated on the dispatcher even when language changes originate elsewhere.
        void Apply()
        {
            if (_shutdownStarted || _l10n is null)
            {
                return;
            }
            if (TrayIcon.GetIcons(this) is not { Count: > 0 } icons)
            {
                return;
            }
            if (icons[0].Menu is not { } menu)
            {
                return;
            }

            foreach (var item in menu.Items.OfType<NativeMenuItem>())
            {
                if (GetMenuKey(item) is { Length: > 0 } key)
                {
                    if (key == "privacy.toggle" && _viewModel is not null && _settingsService is not null)
                    {
                        item.Header = ObservationMenuLabel(_viewModel, _settingsService.Settings, _l10n);
                        continue;
                    }
                    if (key == "tray.open" && _hotkeys is not null && _settingsService is not null)
                    {
                        var settings = _settingsService.Settings;
                        var shortcut = GetHotkeyHealth(_hotkeys, settings).Panel == DiagnosticHotkeyStatus.Ready
                            ? settings.Hotkey.ToString()
                            : _l10n["observe.unavailable"];
                        item.Header = _l10n[key] + " · " + shortcut;
                        continue;
                    }
                    item.Header = _l10n[RecordingMenuKey(
                        key: key,
                        burst: _activeScreenshot?.IsTakingBurst == true,
                        preparing: _activeScreenshot?.IsPreparingRecording == true,
                        paused: _activeScreenshot?.IsRecordingPaused == true)];
                }
            }
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.UIThread.Post(Apply);
        }
    }

    /// <summary>Evaluate the shortcut and pause deadline when the menu opens, without polling in the background.</summary>
    private void RefreshTrayStatus(object? sender, EventArgs args) => ApplyTrayLocalization();

    /// <summary>Distinguishes a permanent block from a temporary pause without altering capture preferences.</summary>
    internal static string ObservationMenuLabel(MainViewModel model, AppSettings settings, ILocalizationService text)
    {
        if (model.ObservationBlockKey is { } reason)
        {
            return text[reason] + " · " + text["tray.settings"];
        }
        return settings.Privacy.IsPaused ? text["observe.resume"] : text["observe.pause"];
    }

    /// <summary>Serializes editor sessions and routes a repeated shortcut to the active recording or OCR job.</summary>
    private async Task StartScreenshotAsync()
    {
        if (_services is null || _settingsService is null || _l10n is null)
        {
            return;
        }
        if (!_settingsService.Settings.ScreenshotHotkeyEnabled)
        {
            return;
        }

        // Auto-repeat on a held hotkey (or a stray double key event) can queue up several of
        // these calls before the first overlay ever shows; without this guard each one spawns
        // its own overlay/capture/save chain, which is what produced the duplicate-save bug.
        if (_shutdownStarted || _restartScreenshot)
        {
            return;
        }
        if (_activeScreenshot is { } current)
        {
            if (current.FinishRecording() || current.CancelPendingFrame())
            {
                return;
            }

            // A new physical press during recognition supersedes the pending text. Wait
            // for teardown before opening another overlay, including its Escape handler.
            if (current.IsRecognizingText)
            {
                _restartScreenshot = true;
                await current.StopAsync();
            }
            return;
        }
        var captureKeys = _hotkeys as SharpHookHotkeyService;
        try
        {
            var requestedAt = _diagnostics.Timestamp();
            _mainWindow?.HidePanel();

            var feedback = _services.GetRequiredService<IFeedbackOverlay>();
            var overlay = new ScreenshotOverlayWindow(
                screenCapture: _services.GetRequiredService<IScreenCaptureService>(),
                l10n: _l10n,
                saveService: _services.GetRequiredService<ScreenshotCaptureService>(),
                settings: _settingsService.Settings,
                feedback: feedback)
            {
                LastSelection = _lastCaptureSelection,
                CaptureDiagnostics = _diagnostics,
                HostShown = () => _diagnostics.RecordOperation(DiagnosticStage.CaptureHostShown,
                    DiagnosticReason.Completed, requestedAt),
                CaptureErrorKey = static () => OperatingSystem.IsMacOSVersionAtLeast(10, 15) &&
                    !PlatformScreenCaptureService.CGPreflightScreenCaptureAccess()
                    ? "screenshot.error.screenPermission" : "screenshot.error.capture",
                RecordingBindings = captureKeys?.CreateRecordingKeyboardBindings()
            };
            _activeScreenshot = overlay;
            overlay.RecordingChanged += SetRecordingMenu;
            overlay.RecordingPreparationChanged += RefreshRecordingMenu;
            overlay.RecordingPauseChanged += RefreshRecordingMenu;

            /// <summary>Updates the recorded stage and the pause or resume action in the tray.</summary>
            void RefreshRecordingMenu(bool _) => SetRecordingMenu(overlay.IsRecording);

            overlay.CaptureFailed += anchor =>
            {
                feedback.Flash(FeedbackKind.Failure, anchor, _l10n[overlay.CaptureErrorKey()]);
            };
            if (captureKeys is not null)
            {
                overlay.RecordingKeyboardChanged += UpdateRecordingKeyboard;
                if (OperatingSystem.IsMacOS())
                {
                    // Each registration has its own identity so a queued key cannot act after OCR resumes the editor.
                    /// <summary>Routes Escape only while this editor owns keyboard input.</summary>
                    void HandleEditorEscape() => _ = overlay.HandleEscapeAsync();
                    captureKeys.ScreenshotEscapeHandler = new Action(HandleEditorEscape);
                    overlay.RecognitionVisibilityChanged += hidden =>
                        captureKeys.ScreenshotEscapeHandler = hidden ? null : new Action(HandleEditorEscape);
                    overlay.InteractionEnded += () => captureKeys.ScreenshotEscapeHandler = null;
                }
                // Acknowledging Escape on the hook thread prevents a busy UI from missing
                // a cancellation that arrives just before the preparation clock ends.
                overlay.RecordingPreparationChanged += preparing =>
                    captureKeys.CancelRecordingPreparation = preparing ? overlay.RecordingPreparationCancellation : null;
            }
            try
            {
                await overlay.RunAsync();
            }
            finally
            {
                overlay.RecordingChanged -= SetRecordingMenu;
                overlay.RecordingPreparationChanged -= RefreshRecordingMenu;
                overlay.RecordingPauseChanged -= RefreshRecordingMenu;
                overlay.RecordingKeyboardChanged -= UpdateRecordingKeyboard;
            }

            /// <summary>Registers a fresh owner so delayed input loses authority once these controls are removed.</summary>
            void UpdateRecordingKeyboard(RecordingKeyboardSession? keyboard)
            {
                if (captureKeys is not null)
                {
                    captureKeys.RecordingKeyboard = keyboard;
                }
            }
        }
        catch (Exception)
        {
            _services.GetRequiredService<IFeedbackOverlay>()
                .Flash(FeedbackKind.Failure, caption: _l10n["screenshot.error.capture"]);
        }
        finally
        {
            if (captureKeys is not null)
            {
                captureKeys.ScreenshotEscapeHandler = null;
                captureKeys.CancelRecordingPreparation = null;
                captureKeys.RecordingKeyboard = null;
            }
            _activeScreenshot = null;
            if (_restartScreenshot)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    _restartScreenshot = false;
                    _ = StartScreenshotAsync();
                });
            }
        }
    }

    /// <summary>Identifies the action that is actually available during preparation, sampling or frame selection.</summary>
    /// <param name="key">Base localization key attached to the recording menu item</param>
    /// <param name="burst">Whether the session is gathering a burst</param>
    /// <param name="preparing">Whether the recording is still preparing</param>
    /// <param name="paused">Whether recording is currently paused</param>
    /// <returns>Localization key for the action available in the current state</returns>
    internal static string RecordingMenuKey(string key, bool burst, bool preparing, bool paused = false) => key switch
    {
        "shot.record.stop" when burst => "shot.burst.stop",
        "shot.record.discard" when preparing => "shot.record.cancelPreparation",
        "shot.record.pause" when paused => "shot.record.resume",
        _ => key
    };

    /// <summary>Exposes recording controls even when there is no space outside a full-screen selection.</summary>
    /// <param name="recording">Whether recording commands should be exposed in the tray</param>
    internal void SetRecordingMenu(bool recording)
    {
        if (TrayIcon.GetIcons(this) is not { Count: > 0 } icons || icons[0].Menu is not { } menu)
        {
            return;
        }
        UpdateRecordingCommands(
            menu: menu,
            text: _l10n,
            recording: recording,
            burst: _activeScreenshot?.IsTakingBurst == true,
            preparing: _activeScreenshot?.IsPreparingRecording == true,
            paused: _activeScreenshot?.IsRecordingPaused == true);
        icons[0].IsVisible = recording || _settingsService?.Settings.ShowTrayIcon == true;
    }

    /// <summary>Keeps the tray accurate even on displays with no room for an on-screen stop button.</summary>
    /// <param name="menu">Tray menu that contains the recording commands</param>
    /// <param name="text">Localizer for recording labels, or null to leave their text as it is</param>
    /// <param name="recording">Whether a recording session needs tray controls</param>
    /// <param name="burst">Whether this session captures a burst</param>
    /// <param name="preparing">Whether the session is still preparing</param>
    /// <param name="paused">Whether the recording is paused</param>
    internal static void UpdateRecordingCommands(NativeMenu menu, ILocalizationService? text, bool recording,
        bool burst, bool preparing, bool paused = false)
    {
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
        {
            var key = GetMenuKey(item);
            if (key is "shot.record.pause" or "shot.record.stop" or "shot.record.discard")
            {
                item.IsVisible = recording && (key switch
                {
                    "shot.record.pause" => !burst && !preparing,
                    "shot.record.stop" => !preparing,
                    _ => true
                });
                if (text is not null)
                {
                    item.Header = text[RecordingMenuKey(
                        key: key,
                        burst: burst,
                        preparing: preparing,
                        paused: paused)];
                }
            }
        }
    }

    /// <summary>Pauses or resumes the active recording, including when its controls cannot fit outside the crop.</summary>
    /// <param name="sender">Tray item for pausing or resuming the recording</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayToggleRecordingPause_Click(object? sender, EventArgs e) => _activeScreenshot?.ToggleRecordingPause();

    /// <summary>Finalizes frames that have already arrived without starting a second editor.</summary>
    /// <param name="sender">Tray item for finishing the recording</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayStopRecording_Click(object? sender, EventArgs e) => _activeScreenshot?.FinishRecording();

    /// <summary>Abandons the private recording before the export step.</summary>
    /// <param name="sender">Tray item for discarding the recording</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayDiscardRecording_Click(object? sender, EventArgs e) => _activeScreenshot?.DiscardRecording();

    /// <summary>Reuses a visible settings editor and detaches the model if window creation fails.</summary>
    public void OpenSettingsWindow()
    {
        if (_services is null || _shutdownStarted || CaptureSessionBlocksWindows)
        {
            return;
        }

        if (_settingsWindow is { IsVisible: true })
        {
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
            return;
        }

        SettingsViewModel? model = null;
        try
        {
            model = _services.GetRequiredService<SettingsViewModel>();
            _settingsWindow = new SettingsWindow(model) { Transfers = _historyTransfers };
            if (_viewModel is { } history)
            {
                _settingsWindow.FlushHistoryForArchive = history.FlushForExportAsync;
            }
            _settingsWindow.DiagnosticsRequested += OpenDiagnostics;
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
            _settingsWindow.Show();
            // An agent app (no Dock icon) is not brought forward by the OS — ask explicitly, or
            // the window opens behind whatever the user was working in.
            _settingsWindow.Activate();
        }
        catch (Exception ex)
        {
            // A window that throws while building itself fails silently: the click lands, nothing
            // opens, and the only trace is an unobserved task exception. Say so, and leave a
            // record — this is exactly how a bad style setter took the whole pane down once.
            model?.Detach();
            _settingsWindow?.Close();
            _settingsWindow = null;
            LogQuitProblem("OpenSettingsWindow", ex);
            _viewModel?.ShowToast(
                message: _l10n?["settings.open.failed"] ?? "Could not open settings",
                actionText: null,
                action: null,
                duration: TimeSpan.FromSeconds(6));
        }
    }

    /// <summary>Publishes panel and screenshot hook availability to local diagnostics.</summary>
    private void UpdateHotkeyHealth()
    {
        if (_shutdownStarted || _hotkeys is null || _settingsService is null)
        {
            return;
        }
        var (panel, screenshot) = GetHotkeyHealth(_hotkeys, _settingsService.Settings);
        if (!_hotkeys.IsInstalled)
        {
            _activeScreenshot?.RevokeRecordingKeyboard();
        }
        _diagnostics.SetHotkeyStatus(DiagnosticHotkey.Panel, panel);
        _diagnostics.SetHotkeyStatus(DiagnosticHotkey.Screenshot, screenshot);
        ApplyTrayLocalization();
    }

    /// <summary>The panel wins duplicate bindings. A running hook alone cannot make a missing binding usable.</summary>
    /// <param name="hooks">Keyboard hook provider used to test installation and shortcut support</param>
    /// <param name="settings">Configured panel and screenshot shortcuts and the screenshot enable flag</param>
    /// <returns>Separate panel and screenshot readiness values accounting for disabled and duplicate bindings</returns>
    internal static (DiagnosticHotkeyStatus Panel, DiagnosticHotkeyStatus Screenshot) GetHotkeyHealth(
        IGlobalHotkeyService hooks, AppSettings settings)
    {
        var installed = hooks.IsInstalled;
        var panel = installed && hooks.SupportsShortcut(settings.Hotkey);
        var screenshot = installed && hooks.SupportsShortcut(settings.ScreenshotHotkey) &&
            !hooks.AreEquivalent(settings.Hotkey, settings.ScreenshotHotkey);
        return (panel ? DiagnosticHotkeyStatus.Ready : DiagnosticHotkeyStatus.Unavailable,
            !settings.ScreenshotHotkeyEnabled ? DiagnosticHotkeyStatus.Disabled :
            screenshot ? DiagnosticHotkeyStatus.Ready : DiagnosticHotkeyStatus.Unavailable);
    }

    /// <summary>Activates the existing diagnostics view or opens a new one backed by this session.</summary>
    private void OpenDiagnostics()
    {
        if (_services is null || _l10n is null)
        {
            return;
        }
        if (_diagnosticsWindow is null)
        {
            _diagnosticsWindow = new DiagnosticsWindow(_diagnostics, _l10n, _services.GetRequiredService<IOcrService>());
            _diagnosticsWindow.Closed += (_, _) => _diagnosticsWindow = null;
            _diagnosticsWindow.Show();
        }
        _diagnosticsWindow.Activate();
    }

    /// <summary>Queues the panel toggle after the native tray click has returned.</summary>
    /// <param name="sender">Native tray icon that requested the toggle</param>
    /// <param name="e">Native tray click notification</param>
    private void Tray_Clicked(object? sender, EventArgs e) =>
        PostPanelInput(() =>
        {
            if (_recovery is not null)
            {
                HandleLaunch(DesktopCommand.Panel, DiagnosticReason.Tray);
                return;
            }
            TogglePanelUnlessCapturing(DiagnosticReason.Tray);
        });

    /// <summary>Keeps panel invocations from overlapping an editor or exposing history to a live capture.</summary>
    /// <param name="reason">Source of the toggle for the local panel diagnostics</param>
    private void TogglePanelUnlessCapturing(DiagnosticReason reason)
    {
        if (!_shutdownStarted && !CaptureSessionBlocksWindows)
        {
            _mainWindow?.TogglePanel(reason);
        }
    }

    /// <summary>Shows the panel without toggling an already visible session off.</summary>
    /// <param name="sender">Tray item that requests the history panel</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayOpen_Click(object? sender, EventArgs e) =>
        PostPanelInput(() => HandleLaunch(DesktopCommand.Panel, DiagnosticReason.Tray));

    /// <summary>Toggles a temporary monitoring pause without changing the saved preference.</summary>
    /// <param name="sender">Tray item that toggles monitoring</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayPause_Click(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() => _mainWindow?.TogglePause());

    /// <summary>Defers activation of the settings editor until the tray menu closes.</summary>
    /// <param name="sender">Tray item that requests the settings window</param>
    /// <param name="e">Native tray click notification</param>
    private void TraySettings_Click(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(OpenSettingsWindow);

    /// <summary>Requests unpinned history clearing after the native tray menu closes.</summary>
    /// <param name="sender">Tray item that requests history clearing</param>
    /// <param name="e">Native tray click notification</param>
    private void TrayClear_Click(object? sender, EventArgs e) =>
        PostPanelInput(() =>
        {
            if (!CaptureSessionBlocksWindows)
            {
                _mainWindow?.RequestPanelClear(fromTray: true);
            }
        });

    /// <summary>Routes a quit from the tray through the normal confirmation flow.</summary>
    /// <param name="sender">Tray item that requests application exit</param>
    /// <param name="e">Native tray click notification</param>
    private async void TrayExit_Click(object? sender, EventArgs e) =>
        await QuitAsync(askConfirm: true);

    /// <summary>Coordinates confirmation, a bounded history flush and teardown of native hooks.</summary>
    /// <param name="askConfirm">Whether to honor confirmation before quitting when the preference is enabled</param>
    private async Task QuitAsync(bool askConfirm)
    {
        if (_shutdownStarted)
        {
            return;
        }

        if (askConfirm && _settingsService?.Settings.ConfirmBeforeQuit == true)
        {
            bool confirmed;
            try
            {
                confirmed = await ConfirmQuitAsync();
            }
            catch (Exception ex)
            {
                // A confirmation that cannot be shown must never become a quit that cannot
                // happen — that is exactly how the tray item ended up doing nothing.
                LogQuitProblem("ConfirmQuit", ex);
                confirmed = true;
            }

            if (!confirmed || _shutdownStarted)
            {
                return;
            }
        }

        _shutdownStarted = true;
        // Stop unpublished captures now, before unrelated archive or queue work can delay cancellation.
        var capture = StopActiveCaptureAsync();
        // Cancel unpublished work before tearing down the view model. A native event
        // already posted still owns its queue update even after cancellation.
        var handoff = _mainWindow?.StopClipActionsAsync() ?? Task.CompletedTask;
        try
        {
            // Cancel before closing the settings window. A blocked filesystem still needs a bounded exit.
            await _historyTransfers.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex)
        {
            LogQuitProblem("FinishArchive", ex);
        }
        if (_activation is not null)
        {
            await TryAsync(_activation.DisposeAsync);
        }
        ActualThemeVariantChanged -= OnThemeChanged;
        if (_settingsService is not null)
        {
            _settingsService.Settings.Privacy.Paused -= ApplyTrayLocalization;
            _settingsService.Settings.Privacy.Resumed -= ApplyTrayLocalization;
        }
        if (TrayIcon.GetIcons(this) is { Count: > 0 } icons && icons[0].Menu is { } menu)
        {
            menu.NeedsUpdate -= RefreshTrayStatus;
        }
        _trayFeedback?.Dispose();

        // History can be much larger than the native service teardown budget. Give it
        // its own deadline before arming the watchdog for the foreground hook thread.
        await AwaitShutdownStepAsync(
            operation: handoff,
            budget: TimeSpan.FromSeconds(12),
            stage: DiagnosticStage.ShutdownHandoff,
            label: "FinishQueueHandoff");
        await AwaitShutdownStepAsync(
            operation: FinishHistoryAsync(capture),
            budget: TimeSpan.FromSeconds(15),
            stage: DiagnosticStage.ShutdownHistory,
            label: "FinishHistory");

        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            Environment.Exit(0);
        });

        await ShutdownServicesAsync();
        _shutdownComplete = true;

        try
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                desktop.Shutdown();
            }
        }
        finally
        {
            _diagnostics.Dispose();
        }
    }

    /// <summary>Completes when the user confirms or dismisses the quit prompt.</summary>
    /// <returns>True when the user confirms quitting, otherwise false</returns>
    private Task<bool> ConfirmQuitAsync()
    {
        var tcs = new TaskCompletionSource<bool>();
        var l10n = _l10n;

        var yes = new Button { Content = l10n?["quit.yes"] ?? "Выйти", Padding = new Thickness(14, 6) };
        var no = new Button { Content = l10n?["quit.no"] ?? "Отмена", Padding = new Thickness(14, 6) };
        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { no, yes }
        };
        var dialog = new Window
        {
            Title = "ClipboardPal",
            Width = 360,
            Height = 150,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            // The tray is the only thing on screen when this appears — it has to come to front.
            Topmost = true,
            ShowInTaskbar = true,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 18,
                Children =
                {
                    new TextBlock
                    {
                        Text = l10n?["quit.confirm"] ?? "Закрыть ClipboardPal?",
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    },
                    buttons
                }
            }
        };

        yes.Click += (_, _) => { tcs.TrySetResult(true); dialog.Close(); };
        no.Click += (_, _) => { tcs.TrySetResult(false); dialog.Close(); };
        dialog.Closed += (_, _) => tcs.TrySetResult(false);

        // Deliberately ownerless. The panel is the only candidate owner and it spends its life
        // hidden off-screen; ShowDialog rejects a non-visible owner outright ("Cannot show
        // window with non-visible owner"), and that exception — swallowed inside the async void
        // tray handler — is why pressing Quit appeared to do nothing at all.
        dialog.Show();
        dialog.Activate();

        return tcs.Task;
    }

    /// <summary>Records only an operation name, timestamp and exception type for lifecycle failures.</summary>
    /// <param name="source">Fixed name of the failed lifecycle operation</param>
    /// <param name="ex">Failure whose runtime type is written to the log</param>
    private static void LogQuitProblem(string source, Exception ex)
    {
        try
        {
            var dir = AppDataPaths.Root;
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "crash.log"),
                $"[{DateTime.Now:O}] {source} {ex.GetType().Name}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never be the reason a quit fails.
        }
    }

    /// <summary>Cancel unfinished capture work and drain any already confirmed archival write.</summary>
    private async Task StopActiveCaptureAsync()
    {
        if (_activeScreenshot is { } screenshot)
        {
            try { await screenshot.StopAsync(); }
            catch (Exception ex) { LogQuitProblem("FinishScreenshot", ex); }
        }
    }

    /// <summary>Join the capture before disposing the panel model and flushing the final history snapshot.</summary>
    /// <param name="capture">Task that stops capture and finishes any confirmed capture write</param>
    private async Task FinishHistoryAsync(Task capture)
    {
        _mainWindow?.StopRegionOcr();
        await capture;

        if (_viewModel is not null)
        {
            await _viewModel.DisposeAsync();
        }
    }

    /// <summary>Stops platform listeners and releases the asynchronous service provider.</summary>
    private async Task ShutdownServicesAsync()
    {
        await TryAsync(() => _settingsService?.DisposeAsync() ?? ValueTask.CompletedTask);
        await TryAsync(() => _hotkeys?.DisposeAsync() ?? ValueTask.CompletedTask);
        await TryAsync(() => _clipboard?.DisposeAsync() ?? ValueTask.CompletedTask);
        await TryAsync(() => _hotEdge?.DisposeAsync() ?? ValueTask.CompletedTask);
        // Async: the container holds IAsyncDisposable-only singletons, which a sync Dispose
        // refuses to tear down.
        await TryAsync(() => _services?.DisposeAsync() ?? ValueTask.CompletedTask);
    }

    /// <summary>Bounds one shutdown step so a stalled native service cannot block the remaining cleanup.</summary>
    /// <param name="dispose">Cleanup callback that is given its own bounded wait</param>
    private static async ValueTask TryAsync(Func<ValueTask> dispose)
    {
        // A blocked platform service must not prevent the remaining services from shutting down.
        try { await dispose().AsTask().WaitAsync(TimeSpan.FromSeconds(1.5)); }
        catch { /* quitting anyway */ }
    }
}
