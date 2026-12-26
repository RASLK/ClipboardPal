using System.Text.Json.Serialization;

namespace ClipboardPal.Core.Models;

public enum ThemeKind
{
    Dark,
    Light,
    System,
    NewYear,
    Dusk,
    Graphite,
    Nordic,
    Aurora,
    Forest,
    Paper,
    Midnight,
    Autumn
}

public enum PanelDock
{
    Bottom,
    Top,
    Left,
    Right
}

/// <summary>Screen corner that activates hot-edge panel show.</summary>
public enum HotEdgeCorner
{
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight
}

public enum ClipAction
{
    Copy,
    CopyAsPlainText,
    Paste,
    PasteAsPlainText
}

public enum HistoryRetention
{
    Day,
    Week,
    Month,
    ThreeMonths,
    SixMonths,
    Year,
    Forever
}

public enum UiLanguage
{
    English = 0,
    Russian = 1,
    German = 2,
    French = 3,
    Chinese = 4,
    Japanese = 5
}

public enum CopySoundKind
{
    Default,
    Soft,
    Click,
    Pop
}

/// <summary>Which clip space the panel is showing.</summary>
public enum PanelSpace
{
    History,
    Queue,
    Trash
}

public enum ClipItemType
{
    Text,
    Image
}

/// <summary>What happened to an image clip's text recognition, as shown on the card.</summary>
public enum OcrStatus
{
    /// <summary>Not attempted — OCR is off, or the clip is not an image.</summary>
    None,
    Running,
    Done,
    /// <summary>The engine worked, the image just has no readable text.</summary>
    NoText,
    Failed
}

/// <summary>Keyboard chord: modifiers + primary key name (A–Z, D0–D9, F1…). Platform-agnostic.</summary>
public sealed class HotkeySpec
{
    /// <summary>Win on Windows, Cmd on macOS, Super on Linux.</summary>
    [JsonIgnore]
    public bool Meta { get; set; } = true;

    public bool Shift { get; set; } = true;
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public string KeyName { get; set; } = "V";

    [JsonIgnore]
    public bool HasModifier => Meta || Shift || Ctrl || Alt;

    /// <summary>A portable shortcut needs a primary key and must never intercept ordinary typing.</summary>
    internal bool IsComplete => HasModifier && !string.IsNullOrWhiteSpace(KeyName);

    /// <summary>Persisted as Win for compatibility with the WPF settings.json.</summary>
    public bool Win
    {
        get => Meta;
        set => Meta = value;
    }

    /// <summary>Formats the full shortcut with platform-specific modifier names.</summary>
    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Meta) parts.Add(OperatingSystem.IsMacOS() ? "Cmd" : "Win");
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add(OperatingSystem.IsMacOS() ? "Option" : "Alt");
        if (Shift) parts.Add("Shift");
        parts.Add(KeyLabel(KeyName));
        return string.Join(" + ", parts);
    }

    /// <summary>Returns just the held keys for panel and quick-slot hints.</summary>
    public string ModifiersLabel()
    {
        var parts = new List<string>(4);
        if (Meta) parts.Add(OperatingSystem.IsMacOS() ? "Cmd" : "Win");
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add(OperatingSystem.IsMacOS() ? "Option" : "Alt");
        if (Shift) parts.Add("Shift");
        return string.Join(" + ", parts);
    }

    /// <summary>
    /// Compact form for on-screen hints, where a spelled-out "Cmd + Shift" is too wide to sit
    /// next to a key cap. macOS gets its canonical glyph order (⌃⌥⇧⌘); elsewhere the words stay,
    /// just without the spaces around the plus.
    /// </summary>
    public string ModifiersGlyph()
    {
        if (!OperatingSystem.IsMacOS())
            return ModifiersLabel().Replace(" + ", "+");

        var glyphs = new System.Text.StringBuilder(4);
        if (Ctrl) glyphs.Append('⌃');
        if (Alt) glyphs.Append('⌥');
        if (Shift) glyphs.Append('⇧');
        if (Meta) glyphs.Append('⌘');
        return glyphs.ToString();
    }

    /// <summary>Displays number-row key names as digits without their internal D prefix.</summary>
    private static string KeyLabel(string name) =>
        name.Length == 2 && name[0] == 'D' && char.IsDigit(name[1]) ? name[1..] : name;
}
