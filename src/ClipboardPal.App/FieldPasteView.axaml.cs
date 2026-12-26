using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal;

/// <summary>Displays the current queue value and the commands for an explicit field paste.</summary>
public partial class FieldPasteView : UserControl
{
    private const int MaxPreviewCharacters = 2048;
    private const int MaxQueueNameCharacters = 256;

    /// <summary>Loads the in-panel field paste view.</summary>
    public FieldPasteView()
    {
        InitializeComponent();
    }

    /// <summary>Displays a one-based field number, a bounded value preview and its actions.</summary>
    internal void ShowStep(ILocalizationService loc, int number, int total, string queueName, string value, bool busy)
    {
        FieldQueueName.Text = LimitDisplayText(queueName, MaxQueueNameCharacters);
        FieldProgress.Text = string.Format(CultureInfo.CurrentCulture, loc["field.progress"], number, total);
        FieldProgressBadge.IsVisible = true;
        FieldNotice.Text = null;
        FieldNotice.IsVisible = false;
        FieldLimit.IsVisible = value.Length > MaxPreviewCharacters;
        FieldLimit.Text = FieldLimit.IsVisible ? loc["field.previewLimit"] : null;
        FieldValue.Text = LimitDisplayText(value, MaxPreviewCharacters);
        FieldValue.IsVisible = true;
        FieldScroll.Offset = default;
        AutomationProperties.SetName(FieldScroll, loc["panel.layout.preview"]);

        FieldHint.Text = busy ? loc["field.sending"] : number < total ? loc["field.next"] : null;
        FieldHint.IsVisible = FieldHint.Text is not null;
        FieldConfirm.Content = loc["field.confirm"];
        FieldConfirm.IsVisible = true;
        FieldConfirm.IsEnabled = !busy;
        FieldCancel.Content = loc["dialog.cancel"];
        FieldCancel.IsEnabled = !busy;
        FieldBody.IsVisible = true;
    }

    /// <summary>Shows a localized outcome with a single command to return to the queue.</summary>
    internal void ShowNotice(ILocalizationService loc, string message)
    {
        FieldQueueName.Text = loc["field.title"];
        FieldProgress.Text = null;
        FieldProgressBadge.IsVisible = false;
        FieldValue.Text = null;
        FieldValue.IsVisible = false;
        FieldLimit.IsVisible = false;
        FieldLimit.Text = null;
        FieldNotice.Text = message;
        FieldNotice.IsVisible = true;
        FieldScroll.Offset = default;
        AutomationProperties.SetName(FieldScroll, FieldQueueName.Text);

        FieldHint.Text = null;
        FieldHint.IsVisible = false;
        FieldConfirm.Content = null;
        FieldConfirm.IsVisible = false;
        FieldConfirm.IsEnabled = false;
        FieldCancel.Content = loc["field.return"];
        FieldCancel.IsEnabled = true;
        FieldBody.IsVisible = true;
    }

    /// <summary>Releases the rendered preview and clears the previous step's scroll position.</summary>
    internal void Clear()
    {
        FieldBody.IsVisible = false;
        FieldLimit.Text = null;
        FieldLimit.IsVisible = false;
        FieldQueueName.Text = null;
        FieldProgress.Text = null;
        FieldValue.Text = null;
        FieldNotice.Text = null;
        FieldHint.Text = null;
        FieldConfirm.Content = null;
        FieldCancel.Content = null;
        FieldScroll.Offset = default;
        AutomationProperties.SetName(FieldScroll, null);
    }

    /// <summary>Scrolls a tall preview or notice without moving keyboard focus away from the action row.</summary>
    internal bool ScrollPreview(Key key)
    {
        var offset = FieldScroll.Offset.Y;
        var page = Math.Max(18, FieldScroll.Viewport.Height - 18);
        var bottom = Math.Max(0, FieldScroll.Extent.Height - FieldScroll.Viewport.Height);
        double? next = key switch
        {
            Key.Up => offset - 18,
            Key.Down => offset + 18,
            Key.PageUp => offset - page,
            Key.PageDown => offset + page,
            Key.Home => 0,
            Key.End => bottom,
            _ => null
        };
        if (next is null)
        {
            return false;
        }
        FieldScroll.Offset = new Vector(0, Math.Clamp(next.Value, 0, bottom));
        return true;
    }

    /// <summary>Bounds display text without splitting a UTF-16 surrogate pair.</summary>
    private static string LimitDisplayText(string text, int limit)
    {
        if (text.Length <= limit)
        {
            return text;
        }

        var length = char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
        return text[..length] + "…";
    }
}
