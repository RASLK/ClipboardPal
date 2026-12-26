using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClipboardPal.Core.Models;

public sealed partial class ClipItem : ObservableObject
{
    public static int GlobalPreviewLength { get; set; } = 400;

    /// <summary>Set at startup so type names follow the UI language.</summary>
    public static Func<string, string>? Localize { get; set; }

    /// <summary>
    /// Resolves card text even before the app has connected the localization provider
    /// </summary>
    /// <param name="key">The resource key for this card label</param>
    /// <param name="fallback">The text to display when no localized value is available</param>
    /// <returns>The localized value or the supplied fallback</returns>
    private static string L(string key, string fallback) => Localize?.Invoke(key) ?? fallback;

    [ObservableProperty]
    [JsonIgnore]
    public partial string? DraftTitle { get; set; }

    /// <summary>Keep keystrokes outside search and persistence until editing finishes.</summary>
    public void BeginEdit()
    {
        DraftTitle = Title;
        IsEditing = true;
    }

    /// <summary>
    /// Promotes the draft title into the saved card once, after clearing the editing state
    /// </summary>
    public void CommitEdit()
    {
        if (!IsEditing)
            return;
        var title = DraftTitle;
        IsEditing = false;
        DraftTitle = null;
        Title = title;
    }

    /// <summary>
    /// Discards the draft and keeps the card's previously saved title
    /// </summary>
    public void CancelEdit()
    {
        IsEditing = false;
        DraftTitle = null;
    }

    /// <summary>
    /// Re-reads the card text that comes from <see cref="Localize"/> and from the relative-time
    /// converter instead of a binding, so a language switch reaches cards that are already shown.
    /// </summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(CreatedAt));
        OnPropertyChanged(nameof(QueueTooltip));
        OnPropertyChanged(nameof(OcrTooltip));
    }

    /// <summary>
    /// Notifies existing card bindings after the configured preview length changes
    /// </summary>
    internal void RefreshPreviewText() => OnPropertyChanged(nameof(PreviewText));

    public Guid Id { get; set; } = Guid.NewGuid();

    public ClipItemType Type { get; set; }

    public string? Text { get; set; }

    public string? ImagePath { get; set; }

    public string Hash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public string? SourceApp { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOcr))]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    [NotifyPropertyChangedFor(nameof(DisplayOcrStatus))]
    [NotifyPropertyChangedFor(nameof(IsOcrNoText))]
    [NotifyPropertyChangedFor(nameof(OcrTooltip))]
    public partial string? OcrText { get; set; }

    /// <summary>Full-image search index retained when a manual crop replaces the card's text.</summary>
    [ObservableProperty]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public partial string? FullImageOcrText { get; set; }

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(DisplayOcrStatus))]
    [NotifyPropertyChangedFor(nameof(IsOcrRunning))]
    [NotifyPropertyChangedFor(nameof(IsOcrFailed))]
    [NotifyPropertyChangedFor(nameof(IsOcrNoText))]
    [NotifyPropertyChangedFor(nameof(OcrTooltip))]
    public partial OcrStatus OcrStatus { get; set; }

    // A region chosen by the user supersedes an earlier automatic pass on the same card.
    internal int OcrGeneration { get; private set; }

    /// <summary>
    /// Marks recognition as running and advances the generation used to reject superseded results
    /// </summary>
    /// <returns>The generation number that identifies the new attempt</returns>
    internal int BeginOcr()
    {
        OcrGeneration++;
        OcrStatus = OcrStatus.Running;
        return OcrGeneration;
    }

    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(OcrTooltip))]
    public partial string? OcrError { get; set; }

    /// <summary>0-1 average confidence from the engine that produced <see cref="OcrText"/>;
    /// null when the engine doesn't report one.</summary>
    [ObservableProperty]
    [JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsOcrLowConfidence))]
    public partial float? OcrConfidence { get; set; }

    public string? LinkUrl { get; set; }

    public string? LinkPreviewTitle { get; set; }

    public string? LinkPreviewDescription { get; set; }

    public bool IsInTrash { get; set; }

    public DateTime? TrashedAt { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayTitle))]
    public partial string? Title { get; set; }

    [ObservableProperty]
    public partial bool IsPinned { get; set; }

    /// <summary>Persisted so the staged queue survives a restart (rebuilt from this flag on load).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueueTooltip))]
    public partial bool IsQueued { get; set; }

    /// <summary>
    /// When the clip was staged. It is separate from <see cref="CreatedAt"/>, which changes
    /// when a clip is used, and supplies the original order in profiles without saved positions.
    /// </summary>
    public DateTime? QueuedAt { get; set; }

    /// <summary>The saved queue position after ordering, independent of when the card was staged.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? QueuePosition { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SlotBadge))]
    [JsonIgnore]
    public partial int SlotNumber { get; set; }

    [ObservableProperty]
    [JsonIgnore]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    [JsonIgnore]
    public partial bool IsSelected { get; set; }

    [ObservableProperty]
    [JsonIgnore]
    public partial bool IsMarked { get; set; }

    [JsonIgnore]
    public string SlotBadge => SlotNumber == 10 ? "0" : SlotNumber.ToString();

    [JsonIgnore]
    public bool HasOcr => !string.IsNullOrWhiteSpace(OcrText);

    /// <summary>
    /// State to display. Live state wins; a clip reloaded from disk has no live state, so text
    /// that survived the restart still reads as recognized.
    /// </summary>
    [JsonIgnore]
    public OcrStatus DisplayOcrStatus =>
        OcrStatus != OcrStatus.None ? OcrStatus :
        HasOcr ? OcrStatus.Done : OcrStatus.None;

    /// <summary>The OCR button only makes sense on cards that hold a picture.</summary>
    [JsonIgnore]
    public bool IsImage => Type == ClipItemType.Image;

    [JsonIgnore]
    public bool IsOcrRunning => DisplayOcrStatus == OcrStatus.Running;

    [JsonIgnore]
    public bool IsOcrFailed => DisplayOcrStatus == OcrStatus.Failed;

    /// <summary>Checked and genuinely empty — distinct from "not tried yet", which looks the
    /// same on the badge unless it is spelled out.</summary>
    [JsonIgnore]
    public bool IsOcrNoText => DisplayOcrStatus == OcrStatus.NoText;

    /// <summary>
    /// What the OCR badge says when hovered. The badge's colour alone cannot answer the only
    /// question the user has — did it read anything, and what.
    /// </summary>
    [JsonIgnore]
    public string OcrTooltip => DisplayOcrStatus switch
    {
        OcrStatus.Running => L("ocr.status.running", "Recognizing…"),
        OcrStatus.Done => string.Format(
            L("ocr.status.done", "Recognized: {0}"),
            FirstLine(OcrText)),
        OcrStatus.NoText => L("ocr.status.noText", "Checked — no text found"),
        OcrStatus.Failed => OcrError is { Length: > 0 } error
            ? error
            : L("ocr.error.failed", "Text recognition failed"),
        _ => L("ocr.status.idle", "Read text from a region of this picture")
    };

    /// <summary>
    /// Uses the first nonempty OCR line segment and limits its excerpt to 80 characters before adding an ellipsis
    /// </summary>
    /// <param name="text">The full recognized text, which may contain line breaks</param>
    /// <returns>The trimmed excerpt, or empty text for a blank input or an initial whitespace-only line</returns>
    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;
        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;
        return line.Length <= 80 ? line : line[..80] + "…";
    }

    /// <summary>A technically-successful recognition that's likely garbled — worth a subtle hint,
    /// not a full failure state.</summary>
    [JsonIgnore]
    public bool IsOcrLowConfidence => HasOcr && OcrConfidence is { } c && c < 0.6f;

    [JsonIgnore]
    public string QueueTooltip => IsQueued
        ? L("tip.queue.remove", "Remove from queue")
        : L("tip.queue.add", "Add to queue");

    [JsonIgnore]
    public string DisplayTitle => ResolveDisplayTitle(out _);

    /// <summary>Captures the title and its origin together, even when two fields have the same value.</summary>
    internal string ResolveDisplayTitle(out bool fromSourceApp)
    {
        fromSourceApp = false;
        if (!string.IsNullOrWhiteSpace(Title))
        {
            return Title;
        }
        if (!string.IsNullOrWhiteSpace(LinkPreviewTitle))
        {
            return LinkPreviewTitle;
        }
        if (!string.IsNullOrWhiteSpace(SourceApp))
        {
            fromSourceApp = true;
            return SourceApp;
        }
        return Type == ClipItemType.Text ? L("type.text", "Text") : L("type.image", "Image");
    }

    [JsonIgnore]
    public string PreviewText
    {
        get
        {
            var t = (Text ?? OcrText ?? LinkPreviewDescription ?? string.Empty).TrimStart('\r', '\n');
            return t.Length <= GlobalPreviewLength ? t : t[..GlobalPreviewLength];
        }
    }
}

/// <summary>Captures persisted values without retaining a live card, its handlers, or copies of its immutable strings.</summary>
/// <param name="clip">The card in the dispatcher turn that owns its current values</param>
internal readonly struct ClipPersistenceSnapshot(ClipItem clip)
{
    public Guid Id { get; } = clip.Id;
    public string? ImagePath { get; } = clip.ImagePath;
    private string? Text { get; } = clip.Text;
    private string Hash { get; } = clip.Hash;
    private string? SourceApp { get; } = clip.SourceApp;
    private string? OcrText { get; } = clip.OcrText;
    private string? FullImageOcrText { get; } = clip.FullImageOcrText;
    private string? LinkUrl { get; } = clip.LinkUrl;
    private string? LinkPreviewTitle { get; } = clip.LinkPreviewTitle;
    private string? LinkPreviewDescription { get; } = clip.LinkPreviewDescription;
    private string? Title { get; } = clip.Title;
    private DateTime CreatedAt { get; } = clip.CreatedAt;
    private DateTime? TrashedAt { get; } = clip.TrashedAt;
    private DateTime? QueuedAt { get; } = clip.QueuedAt;
    private long? QueuePosition { get; } = clip.QueuePosition;
    public ClipItemType Type { get; } = clip.Type;
    private bool IsInTrash { get; } = clip.IsInTrash;
    private bool IsPinned { get; } = clip.IsPinned;
    private bool IsQueued { get; } = clip.IsQueued;

    /// <summary>Populates the writer's private scratch card for immediate, synchronous serialization.</summary>
    internal void PopulateWriterBuffer(ClipItem buffer)
    {
        buffer.Id = Id;
        buffer.Type = Type;
        buffer.ImagePath = ImagePath;
        buffer.Text = Text;
        buffer.Hash = Hash;
        buffer.CreatedAt = CreatedAt;
        buffer.SourceApp = SourceApp;
        buffer.OcrText = OcrText;
        buffer.FullImageOcrText = FullImageOcrText;
        buffer.LinkUrl = LinkUrl;
        buffer.LinkPreviewTitle = LinkPreviewTitle;
        buffer.LinkPreviewDescription = LinkPreviewDescription;
        buffer.IsInTrash = IsInTrash;
        buffer.TrashedAt = TrashedAt;
        buffer.Title = Title;
        buffer.IsPinned = IsPinned;
        buffer.IsQueued = IsQueued;
        buffer.QueuedAt = QueuedAt;
        buffer.QueuePosition = QueuePosition;
    }
}
