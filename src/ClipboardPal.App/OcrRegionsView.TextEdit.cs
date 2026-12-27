using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace ClipboardPal;

public partial class OcrRegionsView
{
    private enum TextEditAction { None, Open, Apply }

    private bool _returnToRegionList;
    private TextEditAction _pendingEnter;

    private OcrRegionEntry? SelectedResult => _plan is { SelectedIndex: >= 0 } plan &&
        plan.Entries[plan.SelectedIndex] is { Status: OcrRegionStatus.Recognized } result ? result : null;

    private bool CanOpenWithEnter => EditTextButton.IsEffectivelyVisible &&
        (EditTextButton.IsFocused || RegionsList.IsKeyboardFocusWithin);

    private bool IsRegionTextFocused => RegionTextField.Child is TextBox { IsFocused: true };

    internal bool IsRegionTextComposing => RegionTextField.Child is TextBox { IsFocused: true } editor &&
        editor.GetVisualDescendants().OfType<TextPresenter>().Any(presenter =>
            !string.IsNullOrEmpty(presenter.PreeditText));

    /// <summary>Localizes the editor actions and routes its apply shortcut before the text box processes it.</summary>
    private void InitializeRegionTextEditing()
    {
        EditTextButton.Content = Label("editText");
        CancelTextEditButton.Content = _loc!["dialog.cancel"];
        ApplyTextEditButton.Content = Label("applyText");
        RegionTextHint.Text = Label("editTextHint", OperatingSystem.IsMacOS() ? "⌘+Enter" : "Ctrl+Enter");
        AddHandler(KeyDownEvent, RegionText_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, RegionText_KeyUp, RoutingStrategies.Tunnel);
    }

    /// <summary>Starts a private edit of the selected result.</summary>
    private void EditText_Click(object? sender, RoutedEventArgs args) => OpenRegionTextEditor(fromList: false);

    /// <summary>Gives the complete text its own field and isolates undo and pending pastes between edits.</summary>
    private void OpenRegionTextEditor(bool fromList)
    {
        if (!CanEdit || !IsEffectivelyVisible || SelectedResult is not { Text: { } text } result)
        {
            return;
        }

        ReleaseRegionTextKey();
        RegionCanvas.CancelGesture();
        _returnToRegionList = fromList;
        RegionTextHeading.Text = Label("editRegionText", _plan!.SelectedIndex + 1);
        AutomationProperties.SetName(RegionTextPreview, Label("item", _plan.SelectedIndex + 1));
        RegionTextPreview.Source = CreateRegionTextPreview(result.Bounds);
        RegionTextError.Text = null;
        var editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(10),
            Text = text,
            CaretIndex = text.Length
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        AutomationProperties.SetLabeledBy(editor, RegionTextHeading);
        editor.CopyingToClipboard += KeepRegionTextPrivate;
        editor.CuttingToClipboard += KeepRegionTextPrivate;
        RegionTextField.Child = editor;
        ShowRegionTextEditor(true);
        editor.Focus();
    }

    /// <summary>Maps source coordinates to the bounded preview, borrowing its pixels without decoding again.</summary>
    private CroppedBitmap CreateRegionTextPreview(PixelRect bounds)
    {
        var image = _image!;
        var preview = image.Preview;
        var scaleX = (double)preview.PixelSize.Width / image.PixelSize.Width;
        var scaleY = (double)preview.PixelSize.Height / image.PixelSize.Height;
        var left = (int)Math.Floor(bounds.X * scaleX);
        var top = (int)Math.Floor(bounds.Y * scaleY);
        var right = Math.Min(preview.PixelSize.Width, (int)Math.Ceiling(bounds.Right * scaleX));
        var bottom = Math.Min(preview.PixelSize.Height, (int)Math.Ceiling(bounds.Bottom * scaleY));
        return new CroppedBitmap { Source = preview, SourceRect = new PixelRect(left, top, right - left, bottom - top) };
    }

    /// <summary>Reserves Enter for an editing action only when its focused control owns the shortcut.</summary>
    private void RegionText_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter)
        {
            return;
        }

        if (_pendingEnter == TextEditAction.None)
        {
            if (args.KeyModifiers == KeyModifiers.None && CanOpenWithEnter)
            {
                _pendingEnter = TextEditAction.Open;
            }
            else if (IsRegionTextFocused &&
                args.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
                !IsRegionTextComposing)
            {
                _pendingEnter = TextEditAction.Apply;
            }
        }
        args.Handled = _pendingEnter != TextEditAction.None;
    }

    /// <summary>Changes pages after Enter is released so repeat keys cannot act on the next focused control.</summary>
    private void RegionText_KeyUp(object? sender, KeyEventArgs args)
    {
        if (_pendingEnter == TextEditAction.None ||
            (args.Key != Key.Enter && args.PhysicalKey is not (PhysicalKey.Enter or PhysicalKey.NumPadEnter)))
        {
            return;
        }

        var action = _pendingEnter;
        _pendingEnter = TextEditAction.None;
        args.Handled = true;
        if (action == TextEditAction.Open && CanOpenWithEnter)
        {
            OpenRegionTextEditor(RegionsList.IsKeyboardFocusWithin);
        }
        else if (action == TextEditAction.Apply && IsRegionTextFocused && !IsRegionTextComposing)
        {
            ApplyRegionTextEdit();
        }
    }

    /// <summary>Clears a held shortcut when focus leaves the window before the key is released.</summary>
    internal void ReleaseRegionTextKey() => _pendingEnter = TextEditAction.None;

    /// <summary>Prevents the field's own copy and cut from publishing an unconfirmed OCR draft.</summary>
    private static void KeepRegionTextPrivate(object? sender, RoutedEventArgs args) => args.Handled = true;

    /// <summary>Returns to the same selection without applying changes from the field.</summary>
    private void CancelTextEdit_Click(object? sender, RoutedEventArgs args) => CloseRegionTextEditor();

    /// <summary>Applies changes to the selected region without combining or publishing them.</summary>
    private void ApplyTextEdit_Click(object? sender, RoutedEventArgs args) => ApplyRegionTextEdit();

    /// <summary>Preserves the typed text when validation fails so the user can correct it in place.</summary>
    private void ApplyRegionTextEdit()
    {
        if (!RegionTextPage.IsEffectivelyVisible || _lifetime is not { IsCancellationRequested: false } ||
            RegionTextField.Child is not TextBox field)
        {
            return;
        }

        var text = field.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            RegionTextError.Text = Label("editTextEmpty");
        }
        else if (!_plan!.EditText(_plan.SelectedIndex, text))
        {
            RegionTextError.Text = Label("editTextTooLong");
        }
        else
        {
            CloseRegionTextEditor();
            return;
        }
        field.Focus();
    }

    /// <summary>Releases the field, restores the region workspace and returns keyboard focus to its entry point.</summary>
    private void CloseRegionTextEditor()
    {
        if (!RegionTextPage.IsVisible)
        {
            return;
        }

        ShowRegionTextEditor(false);
        ReleaseRegionTextEditor();
        RegionTextError.Text = null;
        Refresh();
        if (_returnToRegionList)
        {
            FocusSelectedRegion();
        }
        else
        {
            EditTextButton.Focus();
        }
    }

    /// <summary>Keeps the editor and workspace mutually exclusive for keyboard and pointer input.</summary>
    private void ShowRegionTextEditor(bool show)
    {
        RegionHeading.IsVisible = Workspace.IsVisible = Footer.IsVisible = !show;
        RegionTextPage.IsVisible = show;
    }

    /// <summary>Detaches the editor and its borrowed image before the review releases the source pixels.</summary>
    private void ReleaseRegionTextEditor()
    {
        ReleaseRegionTextKey();
        RegionTextField.Child = null;
        RegionTextPreview.Source = null;
    }
}
