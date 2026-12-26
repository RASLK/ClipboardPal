using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Core.Models;

/// <summary>When to acquire the pixels used for stills and OCR.</summary>
public enum ScreenshotTiming { Live, Frozen }

/// <summary>File export format. Clipboard images and history always retain the original PNG.</summary>
public enum ScreenshotFormat { Png, Jpeg, WebP }

/// <summary>Presentation of clips in the history panel.</summary>
public enum PanelViewMode { Cards, Rows, Preview }

public sealed partial class AppSettings : ObservableObject
{
    /// <summary>
    /// Defaults live in <see cref="ResetToDefaults"/> alone. Partial properties cannot carry
    /// initialisers, and keeping a second copy of every default next to the declarations is
    /// exactly how the two drift apart.
    /// </summary>
    public AppSettings()
    {
        ResetToDefaults();
        SchemaVersion = AppDataPaths.CurrentSchemaVersion;
    }

    /// <summary>Provides inert in-memory preferences when the profile settings cannot safely be opened.</summary>
    /// <returns>Settings with capture, shortcuts and launch at login disabled</returns>
    internal static AppSettings CreateReadOnlyFallback() => new()
    {
        ClipboardMonitoringEnabled = false,
        CaptureImages = false,
        FetchLinkPreview = false,
        LaunchAtLogin = false,
        HotEdgeEnabled = false,
        QuickSlotsEnabled = false,
        QuickModeEnabled = false,
        ScreenshotHotkeyEnabled = false,
        Hotkey = DisabledHotkey(),
        ScreenshotHotkey = DisabledHotkey(),
        PermissionClipboardRead = false,
        PermissionAccessibility = false,
        PermissionScreenRecording = false,
        SkipTrash = false,
        HistoryRetention = HistoryRetention.Forever,
        MaxHistoryItems = int.MaxValue,
        RestoredTrashReviewUntilUtc = DateTime.MaxValue
    };

    /// <summary>Builds a display-safe empty shortcut for a protected profile.</summary>
    /// <returns>A shortcut with no command modifier, shift modifier or key</returns>
    private static HotkeySpec DisabledHotkey() => new() { Meta = false, Shift = false, KeyName = string.Empty };

    // ----- Enable / monitor -----
    [ObservableProperty] public partial bool ClipboardMonitoringEnabled { get; set; }

    [JsonIgnore]
    public ClipboardPrivacy Privacy { get; } = new();

    // ----- General -----
    [ObservableProperty] public partial bool LaunchAtLogin { get; set; }
    [ObservableProperty] public partial bool KeepWindowOnTop { get; set; }
    [ObservableProperty] public partial bool OpenAtPointer { get; set; }
    [ObservableProperty] public partial bool ReducePanelMotion { get; set; }
    [ObservableProperty] public partial bool ShowTrayIcon { get; set; }
    [ObservableProperty] public partial PanelDock PanelDock { get; set; }
    [ObservableProperty] public partial PanelViewMode PanelViewMode { get; set; }
    [ObservableProperty] public partial bool ConfirmBeforeQuit { get; set; }
    [ObservableProperty] public partial double PanelHeight { get; set; }

    // ----- Copy & Paste -----
    [ObservableProperty] public partial bool PlaySoundOnCopy { get; set; }
    [ObservableProperty] public partial CopySoundKind CopySound { get; set; }
    [ObservableProperty] public partial bool AnimateTrayOnCopy { get; set; }
    [ObservableProperty] public partial bool HidePopupAfterCopy { get; set; }
    [ObservableProperty] public partial bool HidePopupAfterPaste { get; set; }
    [ObservableProperty] public partial bool DoubleClickEnabled { get; set; }
    [ObservableProperty] public partial ClipAction DoubleClickAction { get; set; }
    [ObservableProperty] public partial bool QuickSlotsEnabled { get; set; }
    [ObservableProperty] public partial ClipAction QuickSlotAction { get; set; }

    // ----- Appearance -----
    [ObservableProperty] public partial ThemeKind Theme { get; set; }
    [ObservableProperty] public partial UiLanguage Language { get; set; }
    [ObservableProperty] public partial bool SelectLastOnOpen { get; set; }
    [ObservableProperty] public partial bool MoveRecentToTop { get; set; }
    [ObservableProperty] public partial bool ShowClipMenuButtons { get; set; }
    [ObservableProperty] public partial int PopupItemLimit { get; set; }
    [ObservableProperty] public partial int PreviewLength { get; set; }

    // ----- Data -----
    [ObservableProperty] public partial bool SkipTrash { get; set; }
    [ObservableProperty] public partial bool SaveDuplicates { get; set; }
    [ObservableProperty] public partial bool CaptureImages { get; set; }
    [ObservableProperty] public partial string ExcludedApps { get; set; }
    [ObservableProperty] public partial int MaxHistoryItems { get; set; }

    /// <summary>
    /// When true, past clip cards from any app now listed in <see cref="ExcludedApps"/> are
    /// hidden from the quick popup menu (history/queue/trash), not just newly copied ones.
    /// </summary>
    [ObservableProperty] public partial bool HideExcludedAppHistory { get; set; }

    // ----- Link -----
    [ObservableProperty] public partial bool FetchLinkPreview { get; set; }

    // ----- Search -----
    [ObservableProperty] public partial bool SearchCaseSensitive { get; set; }
    [ObservableProperty] public partial bool HighlightSearchMatches { get; set; }
    [ObservableProperty] public partial bool SuggestSearchCorrections { get; set; }
    [ObservableProperty] public partial bool SearchUseRegex { get; set; }

    // ----- History -----
    [ObservableProperty] public partial HistoryRetention HistoryRetention { get; set; }

    /// <summary>
    /// One review period for trash returned from a portable backup. MaxValue denotes a profile that has
    /// not been opened yet. Other profiles omit this field and use the original retention schedule.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [ObservableProperty] public partial DateTime? RestoredTrashReviewUntilUtc { get; set; }

    // ----- Hot edge -----
    [ObservableProperty] public partial bool HotEdgeEnabled { get; set; }
    [ObservableProperty] public partial double HotEdgeDelaySeconds { get; set; }
    [ObservableProperty] public partial HotEdgeCorner HotEdgeCorner { get; set; }

    // ----- Quick mode -----
    [ObservableProperty] public partial bool QuickModeEnabled { get; set; }

    // ----- Queue -----
    [ObservableProperty] public partial bool QueueRemoveAfterPaste { get; set; }

    // ----- Plain text -----
    [ObservableProperty] public partial bool AutoPlainText { get; set; }

    // ----- Permissions (informational / requested) -----
    [ObservableProperty] public partial bool PermissionAccessibility { get; set; }
    [ObservableProperty] public partial bool PermissionScreenRecording { get; set; }
    [ObservableProperty] public partial bool PermissionClipboardRead { get; set; }

    // ----- Hotkey -----
    [ObservableProperty] public partial HotkeySpec Hotkey { get; set; }

    // ----- Screenshot hotkey -----
    [ObservableProperty] public partial bool ScreenshotHotkeyEnabled { get; set; }
    [ObservableProperty] public partial HotkeySpec ScreenshotHotkey { get; set; }
    [ObservableProperty] public partial bool ScreenshotEscSavesOcrText { get; set; }
    [ObservableProperty] public partial ScreenshotTiming ScreenshotTiming { get; set; }
    [ObservableProperty] public partial ScreenshotFormat ScreenshotFormat { get; set; }
    [ObservableProperty] public partial int ScreenshotQuality { get; set; }
    [ObservableProperty] public partial string ScreenshotFolder { get; set; }
    [ObservableProperty] public partial bool AskWhereToSave { get; set; }
    [ObservableProperty] public partial bool RecordGif { get; set; }
    [ObservableProperty] public partial bool RecordMp4 { get; set; }
    [ObservableProperty] public partial int RecordingSeconds { get; set; }

    /// <summary>Keeps the historical GIF flag usable in profiles that predate optional video recording.</summary>
    /// <param name="value">Whether GIF recording is now enabled</param>
    partial void OnRecordGifChanged(bool value)
    {
        if (value)
        {
            RecordMp4 = false;
        }
    }

    /// <summary>A profile can select only one recording format. Both flags off means animated WebP.</summary>
    /// <param name="value">Whether MP4 recording is now enabled</param>
    partial void OnRecordMp4Changed(bool value)
    {
        if (value)
        {
            RecordGif = false;
        }
    }

    /// <summary>Uses the system command modifier for the capture chord on macOS.</summary>
    /// <returns>Shift and the 7 key with Command on macOS or Control on other systems</returns>
    private static HotkeySpec DefaultScreenshotHotkey() => OperatingSystem.IsMacOS()
        ? new HotkeySpec { Meta = true, Shift = true, Ctrl = false, Alt = false, KeyName = "D7" }
        : new HotkeySpec { Meta = false, Shift = true, Ctrl = true, Alt = false, KeyName = "D7" };

    /// <summary>Persisted schema version for forward migrations. Do not reset in ResetToDefaults.</summary>
    [ObservableProperty] public partial int SchemaVersion { get; set; }

    /// <summary>Hide panel when clicking outside it.</summary>
    [ObservableProperty] public partial bool HidePopupOnOutsideClick { get; set; }

    /// <summary>When false (default), the clip cards strip scrolls back to the first card every
    /// time the panel is reopened, instead of staying where the user last swiped to.</summary>
    [ObservableProperty] public partial bool RememberCardPosition { get; set; }

    /// <summary>Restores the original preferences in place so live bindings keep their subscriptions.</summary>
    public void ResetToDefaults()
    {
        ClipboardMonitoringEnabled = true;
        LaunchAtLogin = false;
        KeepWindowOnTop = true;
        OpenAtPointer = true;
        ReducePanelMotion = false;
        CardDensity = CardDensity.Comfortable;
        PanelEffects = PanelEffects.Standard;
        ShowTrayIcon = true;
        PanelDock = PanelDock.Bottom;
        PanelViewMode = PanelViewMode.Cards;
        ConfirmBeforeQuit = true;
        PanelHeight = 296;

        PlaySoundOnCopy = false;
        CopySound = CopySoundKind.Default;
        AnimateTrayOnCopy = true;
        HidePopupAfterCopy = true;
        HidePopupAfterPaste = true;
        HidePopupOnOutsideClick = true;
        DoubleClickEnabled = true;
        DoubleClickAction = ClipAction.Paste;
        QuickSlotsEnabled = true;
        QuickSlotAction = ClipAction.Paste;

        Theme = ThemeKind.Dark;
        Language = UiLanguage.English;
        SelectLastOnOpen = true;
        MoveRecentToTop = true;
        ShowClipMenuButtons = true;
        PopupItemLimit = 200;
        PreviewLength = 400;

        SkipTrash = true;
        SaveDuplicates = false;
        CaptureImages = true;
        ExcludedApps = string.Empty;
        HideExcludedAppHistory = false;
        MaxHistoryItems = 300;

        FetchLinkPreview = false;
        SearchCaseSensitive = false;
        HighlightSearchMatches = true;
        SuggestSearchCorrections = false;
        SearchUseRegex = false;
        HistoryRetention = HistoryRetention.Forever;

        HotEdgeEnabled = false;
        HotEdgeDelaySeconds = 0.2;
        HotEdgeCorner = HotEdgeCorner.BottomRight;
        QuickModeEnabled = false;
        QueueRemoveAfterPaste = true;
        AutoPlainText = false;

        PermissionAccessibility = true;
        PermissionScreenRecording = false;
        PermissionClipboardRead = true;

        Hotkey = new HotkeySpec();
        ScreenshotHotkeyEnabled = true;
        ScreenshotHotkey = DefaultScreenshotHotkey();
        ScreenshotEscSavesOcrText = true;
        ScreenshotTiming = ScreenshotTiming.Live;
        ScreenshotFormat = ScreenshotFormat.Png;
        ScreenshotQuality = 90;
        ScreenshotFolder = string.Empty;
        AskWhereToSave = false;
        RecordGif = false;
        RecordMp4 = false;
        RecordingSeconds = 5;
        RecordingFramesPerSecond = DefaultRecordingFramesPerSecond;
        RememberCardPosition = false;
        // SchemaVersion intentionally preserved / bumped on save.
    }

    /// <summary>
    /// Parsed once per edit rather than once per lookup. Both callers are hot — the capture path
    /// runs on every copy, and the history filter ran this for every card on screen on every
    /// keystroke, re-splitting the same string thousands of times.
    /// </summary>
    private HashSet<string>? _excludedCache;

    /// <summary>Invalidates the lookup when the user edits the exclusion list.</summary>
    /// <param name="value">New exclusion text whose normalized lookup will be built on the next access</param>
    partial void OnExcludedAppsChanged(string value) => _excludedCache = null;

    private HashSet<string> ExcludedSet =>
        _excludedCache ??= BuildExcludedSet(ExcludedApps);

    /// <summary>Accepts a comma, semicolon or line break and normalizes Windows executable names.</summary>
    /// <param name="raw">Process names separated by commas, semicolons or line breaks</param>
    /// <returns>A case-insensitive set of nonempty trimmed names with trailing .exe removed</returns>
    private static HashSet<string> BuildExcludedSet(string raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var range in raw.AsSpan().Split([',', ';', '\r', '\n']))
        {
            var name = raw.AsSpan(range).Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                name = name[..^4];
            }
            if (!name.IsEmpty)
            {
                set.Add(name.ToString());
            }
        }
        return set;
    }

    /// <summary>Gets the normalized exclusion names shared by display and capture filters.</summary>
    /// <returns>The normalized process names used by both exclusion checks</returns>
    public IReadOnlyCollection<string> ExcludedProcessNames() => ExcludedSet;

    /// <summary>Whether a captured item's source process name is on the exclusion list.</summary>
    /// <param name="sourceApp">Source process name from the captured item or null if unknown</param>
    /// <returns>Whether the trimmed name without a trailing .exe matches an excluded name ignoring case</returns>
    public bool IsAppExcluded(string? sourceApp)
    {
        if (string.IsNullOrWhiteSpace(sourceApp) || ExcludedSet.Count == 0)
        {
            return false;
        }

        var name = sourceApp.AsSpan().Trim();
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        return ExcludedSet.GetAlternateLookup<ReadOnlySpan<char>>().Contains(name);
    }
}
