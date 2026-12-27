using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private readonly MainViewModel _main;
    private readonly IAutostartService _autostart;
    private readonly IGlobalHotkeyService _hotkeys;
    private readonly ILocalizationService _l10n;
    private readonly IUpdateService _updates;
    private readonly IOcrService _ocr;

    private UpdateCheck? _pendingUpdate;
    private bool _panelHotkeyRejected;
    private bool _screenshotHotkeyRejected;
    private int _hotkeyCaptureId;

    /// <summary>
    /// Wired by SettingsWindow to show a Yes/Cancel dialog owned by the settings window.
    /// Kept as a callback so this view model stays free of Avalonia dependencies.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    public AppSettings Settings => _settingsService.Settings;
    public MainViewModel History => _main;
    // Opening the editor must never coerce a larger restored profile to the usual control limit.
    public decimal HistoryLimitMaximum { get; }
    public string HistoryLimitHint => string.Format(_l10n["hint.history.limit"], HistoryLimitMaximum);
    public LocView Loc { get; }
    public string PanelHotkeyError => _panelHotkeyRejected ? _l10n["hotkey.conflict.screenshot"]
        : _hotkeys.SupportsShortcut(Settings.Hotkey) ? string.Empty : _l10n["hotkey.unsupported"];
    public string ScreenshotHotkeyError => _screenshotHotkeyRejected || HasAssignedHotkeyConflict
        ? _l10n["hotkey.conflict.panel"]
        : _hotkeys.SupportsShortcut(Settings.ScreenshotHotkey) ? string.Empty : _l10n["hotkey.unsupported"];
    public bool CanToggleScreenshotHotkey => ScreenshotHotkeyEnabled ||
        (!HasAssignedHotkeyConflict && _hotkeys.SupportsShortcut(Settings.ScreenshotHotkey));

    public bool ScreenshotHotkeyEnabled
    {
        get => Settings.ScreenshotHotkeyEnabled;
        set
        {
            if (!value || CanToggleScreenshotHotkey)
            {
                Settings.ScreenshotHotkeyEnabled = value;
            }
        }
    }

    private bool HasAssignedHotkeyConflict => _hotkeys.AreEquivalent(Settings.Hotkey, Settings.ScreenshotHotkey);

    public string AppVersion { get; } =
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "2.0.0";

    public string AppVersionFull => $"v{AppVersion}";

    public string ScreenshotFolderLabel => Settings.AskWhereToSave
        ? _l10n["settings.capture.folder.ask"]
        : string.IsNullOrWhiteSpace(Settings.ScreenshotFolder)
            ? _l10n["settings.capture.folder.default"]
            : Settings.ScreenshotFolder;

    public string ThemeLabel => _l10n[Settings.Theme switch
    {
        ThemeKind.Light => "theme.light",
        ThemeKind.Dark => "theme.dark",
        ThemeKind.NewYear => "theme.newYear",
        ThemeKind.Dusk => "theme.dusk",
        ThemeKind.Graphite => "theme.graphite",
        ThemeKind.Nordic => "theme.nordic",
        ThemeKind.Aurora => "theme.aurora",
        ThemeKind.Forest => "theme.forest",
        ThemeKind.Paper => "theme.paper",
        ThemeKind.Midnight => "theme.midnight",
        ThemeKind.Autumn => "theme.autumn",
        _ => "theme.system"
    }];

    public bool RecordWebP
    {
        get => !Settings.RecordGif && !Settings.RecordMp4;
        set
        {
            if (value)
            {
                Settings.RecordGif = false;
                Settings.RecordMp4 = false;
            }
        }
    }

    public bool RecordGif
    {
        get => Settings.RecordGif;
        set
        {
            if (value)
            {
                Settings.RecordGif = true;
            }
        }
    }

    public bool RecordMp4
    {
        get => Settings.RecordMp4;
        set
        {
            if (value)
            {
                Settings.RecordMp4 = true;
            }
        }
    }

    public bool CanAdjustScreenshotQuality => Settings.ScreenshotFormat != ScreenshotFormat.Png || !Settings.RecordGif;

    public string ScreenshotQualityHint => _l10n[(Settings.ScreenshotFormat, Settings.RecordGif) switch
    {
        (ScreenshotFormat.Png, _) when Settings.RecordMp4 => "settings.capture.mp4.quality.png",
        (ScreenshotFormat.WebP, _) when Settings.RecordMp4 => "settings.capture.mp4.quality.webp",
        (ScreenshotFormat.Png, true) => "settings.capture.quality.png.gif",
        (ScreenshotFormat.Jpeg, true) => "settings.capture.quality.jpeg.gif",
        (ScreenshotFormat.WebP, true) => "settings.capture.quality.webp.gif",
        (ScreenshotFormat.Png, _) => "settings.capture.quality.png",
        (ScreenshotFormat.Jpeg, _) => "settings.capture.quality.jpeg",
        (ScreenshotFormat.WebP, _) => "settings.capture.quality.webp",
        _ => "settings.capture.quality.hint"
    }];

    public string RecordingDurationLabel =>
        string.Format(CultureInfo.CurrentCulture, _l10n["settings.capture.duration.value"], Settings.RecordingSeconds);

    public ObservableCollection<SelectableSourceApp> SourceAppChoices { get; } = [];

    /// <summary>
    /// Which recognition backends this machine can actually use. Populated on demand: probing
    /// Windows OCR costs a PowerShell start-up, and loading the built-in model costs memory that
    /// a user who never opens this pane should not pay for.
    /// </summary>
    public ObservableCollection<OcrEngineStatus> OcrEngines { get; } = [];

    [ObservableProperty]
    private bool _isCheckingOcrEngines;

    [ObservableProperty]
    private bool _hasCheckedOcrEngines;

    [ObservableProperty]
    private string _hotkeyDisplay = string.Empty;

    [ObservableProperty]
    private string _screenshotHotkeyDisplay = string.Empty;

    [ObservableProperty]
    private bool _isCapturingScreenshotHotkey;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    private bool _updateAvailable;

    [ObservableProperty]
    private bool _isCapturingHotkey;

    /// <summary>Connects the settings editor to the current profile and desktop services.</summary>
    public SettingsViewModel(
        SettingsService settingsService,
        MainViewModel main,
        IAutostartService autostart,
        IGlobalHotkeyService hotkeys,
        ILocalizationService l10n,
        IUpdateService updates,
        IOcrService ocr)
    {
        _settingsService = settingsService;
        HistoryLimitMaximum = Math.Max(100_000, Settings.MaxHistoryItems);
        _main = main;
        _autostart = autostart;
        _hotkeys = hotkeys;
        _l10n = l10n;
        _updates = updates;
        _ocr = ocr;
        Loc = new LocView(l10n);
        l10n.LanguageChanged += LanguageChanged;
        HotkeyDisplay = Settings.Hotkey.ToString();
        ScreenshotHotkeyDisplay = Settings.ScreenshotHotkey.ToString();
        // Reflect the OS state. Opening settings must not install or remove an autostart entry.
        Settings.LaunchAtLogin = autostart.IsEnabled;
        Settings.PropertyChanged += SettingsChanged;
    }

    /// <summary>Unsubscribes the closed editor from shared settings and localization events.</summary>
    public void Detach()
    {
        CheckOcrEnginesCommand.Cancel();
        CheckUpdatesCommand.Cancel();
        Settings.PropertyChanged -= SettingsChanged;
        _l10n.LanguageChanged -= LanguageChanged;
        Loc.Detach();
        ConfirmAsync = null;
        ConfirmHistoryClearAsync = null;
        ConfirmHistoryRetentionAsync = null;
        ClearAllHistoryCommand.Cancel();
        ApplyRetentionDraftCommand.Cancel();
        ResetDefaultsCommand.Cancel();
    }

    /// <summary>Refreshes computed labels after switching the UI language.</summary>
    private void LanguageChanged()
    {
        OnPropertyChanged(nameof(HistoryClearFeedback));
        OnPropertyChanged(nameof(HistoryRetentionFeedback));
        OnPropertyChanged(nameof(ResetRetentionFeedback));
        OnPropertyChanged(nameof(HistoryLimitHint));
        OnPropertyChanged(nameof(QuickSlotsHint));
        OnPropertyChanged(nameof(PanelHotkeyError));
        OnPropertyChanged(nameof(ScreenshotHotkeyError));
        OnPropertyChanged(nameof(RecordingDurationLabel));
        OnPropertyChanged(nameof(ScreenshotFolderLabel));
        OnPropertyChanged(nameof(ScreenshotQualityHint));
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(ExcludedAppCountLabel));
    }

    /// <summary>Updates dependent controls and applies desktop settings that take effect immediately.</summary>
    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppSettings.MaxHistoryItems) or nameof(AppSettings.HistoryRetention))
        {
            RefreshRetentionDraft();
        }
        if (e.PropertyName == nameof(AppSettings.Hotkey))
        {
            if (!IsCapturingHotkey)
                HotkeyDisplay = Settings.Hotkey.ToString();
            // The quick-slot chord *is* the hotkey's modifiers — the hint has to follow it.
            OnPropertyChanged(nameof(QuickSlotsHint));
        }
        if (e.PropertyName == nameof(AppSettings.ScreenshotHotkey) && !IsCapturingScreenshotHotkey)
            ScreenshotHotkeyDisplay = Settings.ScreenshotHotkey.ToString();
        if (e.PropertyName is nameof(AppSettings.Hotkey) or nameof(AppSettings.ScreenshotHotkey) or
            nameof(AppSettings.ScreenshotHotkeyEnabled))
        {
            _panelHotkeyRejected = false;
            _screenshotHotkeyRejected = false;
            OnPropertyChanged(nameof(PanelHotkeyError));
            OnPropertyChanged(nameof(ScreenshotHotkeyError));
            OnPropertyChanged(nameof(ScreenshotHotkeyEnabled));
            OnPropertyChanged(nameof(CanToggleScreenshotHotkey));
        }
        if (e.PropertyName == nameof(AppSettings.LaunchAtLogin))
            _autostart.SetEnabled(Settings.LaunchAtLogin);
        if (e.PropertyName == nameof(AppSettings.ExcludedApps))
        {
            RefreshSourceAppChoices();
            OnPropertyChanged(nameof(ExcludedAppCount));
            OnPropertyChanged(nameof(ExcludedAppCountLabel));
        }
        if (e.PropertyName == nameof(AppSettings.Theme))
        {
            OnPropertyChanged(nameof(ThemeLabel));
        }
        if (e.PropertyName is nameof(AppSettings.RecordGif) or nameof(AppSettings.RecordMp4))
        {
            OnPropertyChanged(nameof(RecordWebP));
            OnPropertyChanged(nameof(RecordGif));
            OnPropertyChanged(nameof(RecordMp4));
        }
        if (e.PropertyName is nameof(AppSettings.ScreenshotFormat) or nameof(AppSettings.RecordGif) or nameof(AppSettings.RecordMp4))
        {
            OnPropertyChanged(nameof(CanAdjustScreenshotQuality));
            OnPropertyChanged(nameof(ScreenshotQualityHint));
        }
        if (e.PropertyName == nameof(AppSettings.RecordingSeconds))
        {
            OnPropertyChanged(nameof(RecordingDurationLabel));
        }
        if (e.PropertyName is nameof(AppSettings.ScreenshotFolder) or nameof(AppSettings.AskWhereToSave))
        {
            OnPropertyChanged(nameof(ScreenshotFolderLabel));
        }
    }

    /// <summary>Asks on the first save and remembers the chosen folder for later saves.</summary>
    [RelayCommand]
    private void RememberScreenshotFolder()
    {
        Settings.ScreenshotFolder = string.Empty;
        Settings.AskWhereToSave = false;
    }

    /// <summary>Requests a save dialog for each screenshot or recording and forgets the custom folder.</summary>
    [RelayCommand]
    private void AskForScreenshotFolder()
    {
        Settings.AskWhereToSave = true;
        Settings.ScreenshotFolder = string.Empty;
    }

    /// <summary>Uses the chosen local folder for subsequent screenshots and recordings.</summary>
    public void SetScreenshotFolder(string path)
    {
        Settings.ScreenshotFolder = path;
        Settings.AskWhereToSave = false;
    }

    /// <summary>Spells out the actual chord — "Win/Cmd + 1-9" was a guess that stopped being
    /// true the moment the user rebound the hotkey (the default already needs Shift too).</summary>
    public string QuickSlotsHint =>
        string.Format(_l10n["hint.quickslots"], Settings.Hotkey.ModifiersLabel());

    /// <summary>
    /// Rebuilds the distinct source-app list for the exclusions picker (from history + trash).
    /// Apps already on the exclusion list are left out - re-adding them is pointless.
    /// </summary>
    public void RefreshSourceAppChoices()
    {
        var excluded = new HashSet<string>(Settings.ExcludedProcessNames(), StringComparer.OrdinalIgnoreCase);

        var apps = _main.Items
            .Concat(_main.TrashItems)
            .Select(static i => i.SourceApp)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .Select(static s => s!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static s => s, StringComparer.OrdinalIgnoreCase)
            .Where(name => !excluded.Contains(NormalizeProcessName(name)))
            .ToList();

        SourceAppChoices.Clear();
        foreach (var app in apps)
            SourceAppChoices.Add(new SelectableSourceApp(app));

        OnPropertyChanged(nameof(HasSourceAppChoices));
    }

    public bool HasSourceAppChoices => SourceAppChoices.Count > 0;

    public int ExcludedAppCount => Settings.ExcludedProcessNames().Count;

    public string ExcludedAppCountLabel =>
        string.Format(CultureInfo.CurrentCulture, _l10n["settings.excluded.count"], ExcludedAppCount);

    /// <summary>Adds every checked app in <see cref="SourceAppChoices"/> to the exclusion list at once.</summary>
    [RelayCommand]
    private void AddSelectedSourceApps()
    {
        var selected = SourceAppChoices.Where(static a => a.IsSelected).Select(static a => a.Name).ToList();
        if (selected.Count == 0)
            return;

        var current = Settings.ExcludedApps;
        foreach (var name in selected)
        {
            var normalized = NormalizeProcessName(name);
            if (Settings.ExcludedProcessNames().Contains(normalized))
                continue;
            current = AppendExcluded(current, name);
        }

        Settings.ExcludedApps = current;
    }

    /// <summary>
    /// Answers "why did nothing get recognized" without the user having to guess: each backend
    /// reports ready, or says what is missing (no language pack, models absent from the build).
    /// </summary>
    [RelayCommand]
    private async Task CheckOcrEnginesAsync(CancellationToken cancellationToken)
    {
        if (IsCheckingOcrEngines)
            return;

        IsCheckingOcrEngines = true;
        try
        {
            var statuses = await _ocr.ProbeAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            OcrEngines.Clear();
            foreach (var status in statuses)
                OcrEngines.Add(status);
            HasCheckedOcrEngines = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The closed editor no longer owns a slot in the shared diagnostics queue.
        }
        catch (Exception ex)
        {
            OcrEngines.Clear();
            OcrEngines.Add(new OcrEngineStatus(_l10n["ocr.engines.title"], false, ex.Message));
            HasCheckedOcrEngines = true;
        }
        finally
        {
            IsCheckingOcrEngines = false;
        }
    }

    /// <summary>Waits for a replacement panel shortcut and rejects conflicts with screenshot capture.</summary>
    [RelayCommand]
    private void BeginHotkeyCapture()
    {
        CancelScreenshotHotkeyCapture();
        var captureId = ++_hotkeyCaptureId;
        _panelHotkeyRejected = false;
        OnPropertyChanged(nameof(PanelHotkeyError));
        IsCapturingHotkey = true;
        HotkeyDisplay = _l10n["hotkey.press"];
        _hotkeys.BeginCapture(spec =>
        {
            if (captureId != _hotkeyCaptureId)
            {
                return;
            }

            IsCapturingHotkey = false;
            if (spec is not null && Settings.ScreenshotHotkeyEnabled &&
                _hotkeys.AreEquivalent(spec, Settings.ScreenshotHotkey))
            {
                _panelHotkeyRejected = true;
                OnPropertyChanged(nameof(PanelHotkeyError));
            }
            else if (spec is not null)
            {
                Settings.Hotkey = spec;
            }
            HotkeyDisplay = Settings.Hotkey.ToString();
        });
    }

    /// <summary>Stops panel shortcut capture and restores the current shortcut label.</summary>
    [RelayCommand]
    private void CancelHotkeyCapture()
    {
        if (!IsCapturingHotkey)
        {
            return;
        }

        _hotkeyCaptureId++;
        _hotkeys.EndCapture();
        IsCapturingHotkey = false;
        HotkeyDisplay = Settings.Hotkey.ToString();
    }

    /// <summary>Waits for a replacement screenshot shortcut and rejects conflicts with the panel shortcut.</summary>
    [RelayCommand]
    private void BeginScreenshotHotkeyCapture()
    {
        CancelHotkeyCapture();
        var captureId = ++_hotkeyCaptureId;
        _screenshotHotkeyRejected = false;
        OnPropertyChanged(nameof(ScreenshotHotkeyError));
        IsCapturingScreenshotHotkey = true;
        ScreenshotHotkeyDisplay = _l10n["hotkey.press"];
        _hotkeys.BeginCapture(spec =>
        {
            if (captureId != _hotkeyCaptureId)
            {
                return;
            }

            IsCapturingScreenshotHotkey = false;
            if (spec is not null && Settings.ScreenshotHotkeyEnabled && _hotkeys.AreEquivalent(spec, Settings.Hotkey))
            {
                _screenshotHotkeyRejected = true;
                OnPropertyChanged(nameof(ScreenshotHotkeyError));
            }
            else if (spec is not null)
            {
                Settings.ScreenshotHotkey = spec;
            }
            ScreenshotHotkeyDisplay = Settings.ScreenshotHotkey.ToString();
        });
    }

    /// <summary>Stops screenshot shortcut capture and restores the current shortcut label.</summary>
    [RelayCommand]
    private void CancelScreenshotHotkeyCapture()
    {
        if (!IsCapturingScreenshotHotkey)
        {
            return;
        }

        _hotkeyCaptureId++;
        _hotkeys.EndCapture();
        IsCapturingScreenshotHotkey = false;
        ScreenshotHotkeyDisplay = Settings.ScreenshotHotkey.ToString();
    }

    /// <summary>Checks for a newer release and publishes its status to the settings footer.</summary>
    [RelayCommand]
    private async Task CheckUpdatesAsync(CancellationToken cancellationToken)
    {
        UpdateAvailable = false;
        _pendingUpdate = null;
        UpdateStatus = _l10n["upd.checking"];
        try
        {
            var check = await _updates.CheckAsync(cancellationToken).ConfigureAwait(true);
            cancellationToken.ThrowIfCancellationRequested();
            if (!check.UpdateAvailable)
            {
                UpdateStatus = string.Format(_l10n["upd.uptodate"], check.Current.ToString(3));
                return;
            }

            _pendingUpdate = check;
            UpdateStatus = string.Format(_l10n["upd.available"], check.Latest.ToString(3));
            UpdateAvailable = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Closing the window cancels a check, never an installation already approved by the user.
        }
        catch (Exception ex)
        {
            UpdateStatus = $"{_l10n["upd.error"]}{Environment.NewLine}{ex.Message}";
        }
    }

    /// <summary>Installs the selected release or opens its download page when direct installation is unavailable.</summary>
    [RelayCommand]
    private async Task InstallUpdateAsync()
    {
        if (_pendingUpdate is not { } update)
            return;

        if (!update.CanAutoInstall)
        {
            // A dev/portable run has no matching release package — hand over to the browser.
            UpdateStatus = _l10n["upd.manual"];
            _updates.OpenReleasePage(update);
            return;
        }

        UpdateAvailable = false;
        try
        {
            var progress = new Progress<int>(p => UpdateStatus = string.Format(_l10n["upd.downloading"], p));
            await _updates.InstallAsync(update, progress).ConfigureAwait(true);
            UpdateStatus = _l10n["upd.restart"];
        }
        catch (Exception ex)
        {
            UpdateStatus = $"{_l10n["upd.error"]}{Environment.NewLine}{ex.Message}";
            UpdateAvailable = true;
        }
    }

    /// <summary>Confirms restoration before handing the saved recovery copy back to history.</summary>
    [RelayCommand]
    private async Task RestoreHistoryAsync()
    {
        if (_main.CanRestoreHistory && ConfirmAsync is not null &&
            await ConfirmAsync(_l10n["history.restore.confirm"], _l10n["history.restore"]))
        {
            await _main.RestoreHistoryAsync();
        }
    }

    /// <summary>Shows non-sensitive counts for one unfiltered history and requires explicit approval of that selection.</summary>
    public Func<HistoryClearPreview, Task<bool>>? ConfirmHistoryClearAsync { get; set; }

    private string? _clearFeedbackKey;
    public string? HistoryClearFeedback => _clearFeedbackKey is null ? null : _l10n[_clearFeedbackKey];

    /// <summary>Publishes the outcome without including paths or clipboard content in the settings window.</summary>
    private void SetClearFeedback(string? key)
    {
        _clearFeedbackKey = key;
        OnPropertyChanged(nameof(HistoryClearFeedback));
    }

    /// <summary>Clear only the reviewed history. Dismissal, parent shutdown and stale consent never authorize a new write.</summary>
    [RelayCommand]
    private async Task ClearAllHistoryAsync(CancellationToken cancellationToken)
    {
        if (ConfirmHistoryClearAsync is not { } confirm)
        {
            return;
        }
        SetClearFeedback(null);
        try
        {
            var selection = await _main.PreviewHistoryClearAsync(cancellationToken);
            if (cancellationToken.IsCancellationRequested || ConfirmHistoryClearAsync != confirm)
            {
                return;
            }
            if (selection is null)
            {
                SetClearFeedback("history.purge.blocked");
                return;
            }
            if (!await confirm(selection.Preview) || cancellationToken.IsCancellationRequested ||
                ConfirmHistoryClearAsync != confirm)
            {
                return;
            }
            SetClearFeedback("history.purge.busy");
            var outcome = await _main.ClearReviewedHistoryAsync(selection, cancellationToken);
            if (!cancellationToken.IsCancellationRequested)
            {
                SetClearFeedback(outcome switch
                {
                    HistoryClearOutcome.Saved => "history.purge.done",
                    HistoryClearOutcome.CleanupPending => "history.purge.pending",
                    HistoryClearOutcome.Stale => "history.purge.stale",
                    HistoryClearOutcome.Blocked => "history.purge.blocked",
                    _ => "history.purge.failed"
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The owner window closed before the operation reached its commit boundary.
        }
    }

    /// <summary>Restores defaults, asking for separate approval when the reset affects retained cards.</summary>
    [RelayCommand]
    private async Task ResetDefaultsAsync(CancellationToken cancellationToken)
    {
        // Reset changes the deletion destination to the default before a lower limit takes effect.
        if (ConfirmAsync is not null &&
            !await ConfirmAsync(_l10n["settings.reset.confirm"], _l10n["settings.reset.confirm.yes"]).ConfigureAwait(true))
        {
            return;
        }
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var defaults = HistoryRetentionPolicy.Read(new AppSettings());
        var current = HistoryRetentionPolicy.Read(Settings);
        if ((defaults.Limit != current.Limit || defaults.Period != current.Period) &&
            await ReviewAndApplyRetentionAsync(defaults, reset: true, cancellationToken) != RetentionReviewOutcome.Applied)
        {
            return;
        }

        Settings.ResetToDefaults();
        DiscardRetentionDraft();
        Settings.LaunchAtLogin = _autostart.IsEnabled;
        HotkeyDisplay = Settings.Hotkey.ToString();
        ScreenshotHotkeyDisplay = Settings.ScreenshotHotkey.ToString();
        _l10n.SetLanguage(Settings.Language);
    }

    /// <summary>Flushes the current preferences to the profile when settings closes.</summary>
    public async Task SaveAsync() => await _settingsService.SaveAsync();

    /// <summary>Normalizes an application name before comparing it with stored exclusions.</summary>
    private static string NormalizeProcessName(string name)
    {
        var s = name.Trim();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            s = s[..^4];
        return s.ToLowerInvariant();
    }

    /// <summary>Adds an excluded application using the separator already present in the list.</summary>
    private static string AppendExcluded(string current, string app)
    {
        if (string.IsNullOrWhiteSpace(current))
            return app;

        var trimmed = current.TrimEnd();
        var sep = trimmed.Contains('\n') || trimmed.Contains('\r') ? "\n" : ", ";
        return trimmed + sep + app;
    }
}
