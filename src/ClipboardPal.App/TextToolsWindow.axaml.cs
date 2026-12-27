using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Edits a private draft. Only an explicit copy publishes it to the clipboard.</summary>
internal partial class TextToolsWindow : Window
{
    private readonly string[] _parts;
    private readonly ILocalizationService _l10n;
    private readonly IClipboardWatcher _clipboard;
    private readonly CancellationTokenSource _closed = new();
    private CancellationTokenSource? _detection;
    private IReadOnlyList<TextAction> _suggestions = [];
    private (string Before, string After, int Caret)? _undo;
    private bool _busy;

    /// <summary>Builds a private editable draft from selected clip text in selection order.</summary>
    /// <param name="parts">Original text parts in selection order</param>
    /// <param name="l10n">Localization service for editor labels and status</param>
    /// <param name="clipboard">Clipboard writer used after an explicit copy</param>
    public TextToolsWindow(string[] parts, ILocalizationService l10n, IClipboardWatcher clipboard)
        : this(
            parts: parts,
            l10n: l10n,
            clipboard: clipboard,
            initialAction: null)
    {
    }

    /// <summary>Uses the palette's explicitly selected operation as the first undoable draft edit.</summary>
    /// <param name="parts">Original text parts in selection order</param>
    /// <param name="l10n">Localization service for editor labels and status</param>
    /// <param name="clipboard">Clipboard writer used after an explicit copy</param>
    /// <param name="initialAction">Optional transformation to apply when the editor opens</param>
    internal TextToolsWindow(string[] parts, ILocalizationService l10n, IClipboardWatcher clipboard, TextAction? initialAction)
    {
        _parts = parts;
        _l10n = l10n;
        _clipboard = clipboard;
        InitializeComponent();
        Title = Header.Text = l10n["tools.title"];
        AutomationProperties.SetName(Editor, Title);
        Editor.CopyingToClipboard += DraftClipboard_Storing;
        Editor.CuttingToClipboard += DraftClipboard_Storing;
        AutomationProperties.SetName(SeparatorChoice, l10n["tools.separator"]);
        AutomationProperties.SetName(CustomSeparator, l10n["tools.custom"]);
        SeparatorChoice.ItemsSource = new[] { l10n["tools.lines"], l10n["tools.space"], l10n["tools.comma"], l10n["tools.custom"] };
        SeparatorChoice.SelectedIndex = 0;
        JoinOptions.IsVisible = parts.Length > 1;
        JoinButton.Content = l10n["tools.join"];
        ActionsButton.Content = l10n["tools.action.menu"];
        UndoActionButton.Content = l10n["tools.action.undo"];
        CancelButton.Content = l10n["dialog.close"];
        CopyButton.Content = l10n["tools.copy"];
        Editor.Text = string.Join(Environment.NewLine, parts);
        Message.Text = l10n["tools.hint"];
        UpdateControls();
        Opened += async (_, _) =>
        {
            Editor.Focus();
            if (initialAction is { } action)
            {
                await ApplyAsync(action);
            }
        };
        Closed += (_, _) =>
        {
            _detection?.Cancel();
            _closed.Cancel();
            _closed.Dispose();
        };
    }

    /// <summary>Reveals the custom separator field when that option is selected.</summary>
    /// <param name="sender">Separator picker whose selection changed</param>
    /// <param name="e">Selection change notification</param>
    private void Separator_Changed(object? sender, SelectionChangedEventArgs e) =>
        CustomSeparator.IsVisible = SeparatorChoice.SelectedIndex == 3;

    /// <summary>Rebuilds the draft from the original clip parts with the chosen separator.</summary>
    /// <param name="sender">Join button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private void Join_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }
        var separator = SeparatorChoice.SelectedIndex switch
        {
            1 => " ",
            2 => ", ",
            3 => CustomSeparator.Text,
            _ => Environment.NewLine
        };
        ReplaceDraft(string.Join(separator, _parts));
        Message.Text = _l10n["tools.hint"];
        Editor.Focus();
    }

    /// <summary>Refreshes suggestions after typing settles and discards results for obsolete drafts.</summary>
    /// <param name="sender">Draft editor whose text changed</param>
    /// <param name="e">Text edit notification that invalidates earlier suggestions</param>
    private async void Draft_Changed(object? sender, TextChangedEventArgs e)
    {
        _detection?.Cancel();
        _suggestions = [];
        SuggestedAction.IsVisible = false;
        UpdateControls();
        if (_closed.IsCancellationRequested || string.IsNullOrEmpty(Editor.Text))
        {
            return;
        }

        var input = Editor.Text;
        using var request = new CancellationTokenSource();
        _detection = request;
        var token = request.Token;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(120), token);
            var suggestions = await Task.Run(() => TextActions.Detect(input, token), token);
            if (!token.IsCancellationRequested && ReferenceEquals(input, Editor.Text) && suggestions.Count != 0)
            {
                _suggestions = suggestions;
                var label = ActionLabel(suggestions[0]);
                SuggestedLabel.Text = label;
                AutomationProperties.SetName(SuggestedAction, label);
                ToolTip.SetTip(SuggestedAction, label);
                SuggestedAction.IsVisible = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_detection, request))
            {
                _detection = null;
            }
        }
    }

    /// <summary>Opens contextual choices and the full set of draft actions.</summary>
    /// <param name="sender">Actions button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private void Actions_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            return;
        }

        var menu = new MenuFlyout();
        foreach (var action in _suggestions)
        {
            menu.Items.Add(CreateActionItem(action));
        }
        if (_suggestions.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        AddActionGroup(menu, "json", TextAction.FormatJson, TextAction.CompactJson, TextAction.LinesToJson);
        AddActionGroup(menu, "lines", TextAction.LinesToSqlIn, TextAction.SortLines, TextAction.DistinctLines, TextAction.NumberLines);
        AddActionGroup(menu, "timestamps", TextAction.UnixSecondsToDate, TextAction.UnixMillisecondsToDate,
            TextAction.DateToUnixSeconds, TextAction.DateToUnixMilliseconds);
        AddActionGroup(menu, "url", TextAction.RemoveUrlTracking, TextAction.UrlEncode, TextAction.UrlDecode);
        AddActionGroup(menu, "base64", TextAction.EncodeBase64, TextAction.DecodeBase64);
        AddActionGroup(menu, "path", TextAction.PathName, TextAction.PathDirectory, TextAction.PathToFileUrl, TextAction.FileUrlToPath);
        AddActionGroup(menu, "case", TextAction.CamelCase, TextAction.PascalCase, TextAction.SnakeCase);
        menu.Items.Add(CreateActionItem(TextAction.HexToRgb));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateActionItem(TextAction.GenerateUuid));
        menu.Items.Add(CreateMenuItem(_l10n["tools.insertDate"], () => InsertAtSelection(DateTime.Now.ToShortDateString())));
        menu.Items.Add(CreateMenuItem(_l10n["tools.insertTime"], () => InsertAtSelection(DateTime.Now.ToShortTimeString())));
        menu.ShowAt(ActionsButton);
    }

    /// <summary>Adds a submenu for related transformations.</summary>
    /// <param name="menu">Menu receiving the new group</param>
    /// <param name="name">Suffix of the group's localization key</param>
    /// <param name="actions">Transformations offered in the submenu, in display order</param>
    private void AddActionGroup(MenuFlyout menu, string name, params TextAction[] actions)
    {
        var group = new MenuItem { Header = _l10n[$"tools.action.group.{name}"] };
        foreach (var action in actions)
        {
            group.Items.Add(CreateActionItem(action));
        }
        menu.Items.Add(group);
    }

    /// <summary>Creates a menu action that evaluates the current draft when invoked.</summary>
    /// <param name="action">Operation to run against the current draft when selected</param>
    /// <returns>Menu item enabled for UUID generation or when the editor contains text</returns>
    private MenuItem CreateActionItem(TextAction action)
    {
        var item = new MenuItem
        {
            Header = ActionLabel(action),
            IsEnabled = action == TextAction.GenerateUuid || !string.IsNullOrEmpty(Editor.Text)
        };
        item.Click += async (_, _) => await ApplyAsync(action);
        return item;
    }

    /// <summary>Creates an insertion item with a local callback.</summary>
    /// <param name="label">Caption displayed for the insertion choice</param>
    /// <param name="run">Operation invoked when the item is clicked</param>
    /// <returns>Menu item wired to the insertion callback</returns>
    private static MenuItem CreateMenuItem(string label, Action run)
    {
        var item = new MenuItem { Header = label };
        item.Click += (_, _) => run();
        return item;
    }

    /// <summary>Returns the translated label for a typed operation.</summary>
    /// <param name="action">Draft operation whose name is needed</param>
    /// <returns>Caption for the operation in the current language</returns>
    private string ActionLabel(TextAction action) => _l10n[$"tools.action.{action}"];

    /// <summary>Applies the first contextual action on explicit click.</summary>
    /// <param name="sender">Suggested action button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private async void SuggestedAction_Click(object? sender, RoutedEventArgs e)
    {
        if (_suggestions.Count > 0)
        {
            await ApplyAsync(_suggestions[0]);
        }
    }

    /// <summary>Runs a transformation against the captured draft and keeps the text on failure or cancellation.</summary>
    /// <param name="action">Operation to insert generated text or transform the current draft</param>
    private async Task ApplyAsync(TextAction action)
    {
        if (_busy || _closed.IsCancellationRequested)
        {
            return;
        }
        if (action == TextAction.GenerateUuid)
        {
            TextActions.TryApply(string.Empty, action, out var uuid);
            InsertAtSelection(uuid);
            return;
        }
        if (string.IsNullOrEmpty(Editor.Text))
        {
            return;
        }

        var input = Editor.Text;
        var token = _closed.Token;
        SetBusy(true);
        try
        {
            var (output, failure) = await Task.Run(() =>
            {
                var applied = TextActions.TryApply(
                    input: input,
                    action: action,
                    output: out var text,
                    failure: out var error,
                    cancellationToken: token);
                return (applied ? text : null, error);
            }, token);
            if (!token.IsCancellationRequested && ReferenceEquals(input, Editor.Text))
            {
                if (output is not null)
                {
                    ReplaceDraft(output);
                }
                Message.Text = _l10n[failure switch
                {
                    TextActionFailure.None => "tools.hint",
                    TextActionFailure.InvalidBase64 => "tools.action.error.base64",
                    TextActionFailure.InvalidUtf8 => "tools.action.error.utf8",
                    TextActionFailure.Base64TooLarge => "tools.action.error.base64Size",
                    TextActionFailure.InvalidPath => "tools.action.error.path",
                    _ => "tools.invalid"
                }];
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                SetBusy(false);
            }
        }
    }

    /// <summary>Inserts generated text at the draft selection and places the caret after the insertion.</summary>
    /// <param name="value">Text to insert in place of the active draft selection</param>
    private void InsertAtSelection(string value)
    {
        if (_busy || _closed.IsCancellationRequested)
        {
            return;
        }

        var input = Editor.Text ?? string.Empty;
        var start = Math.Min(Editor.SelectionStart, Editor.SelectionEnd);
        var end = Math.Max(Editor.SelectionStart, Editor.SelectionEnd);
        ReplaceDraft(string.Concat(input.AsSpan(0, start), value, input.AsSpan(end)));
        Editor.CaretIndex = Editor.SelectionStart = Editor.SelectionEnd = start + value.Length;
        Message.Text = _l10n["tools.hint"];
        Editor.Focus();
    }

    /// <summary>Records one tool change separately from Avalonia's keyboard-edit history.</summary>
    /// <param name="text">Replacement text used as the new draft and as the undo comparison value</param>
    private void ReplaceDraft(string text)
    {
        var before = Editor.Text ?? string.Empty;
        if (string.Equals(before, text, StringComparison.Ordinal))
        {
            return;
        }

        _undo = (before, text, Editor.CaretIndex);
        Editor.Text = text;
        UpdateControls();
    }

    /// <summary>Restores the last tool input while the draft still contains that tool's result.</summary>
    /// <param name="sender">Undo action button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private void UndoAction_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy || _undo is not { } entry || !string.Equals(Editor.Text, entry.After, StringComparison.Ordinal))
        {
            return;
        }

        _undo = null;
        Editor.Text = entry.Before;
        Editor.CaretIndex = Editor.SelectionStart = Editor.SelectionEnd = entry.Caret;
        Message.Text = _l10n["tools.hint"];
        UpdateControls();
        Editor.Focus();
    }

    /// <summary>Preserves the original transformation entry point used by the panel regression tests.</summary>
    /// <param name="input">Complete input to transform</param>
    /// <param name="operation">Legacy operation identifier used by panel regression tests</param>
    /// <returns>Text produced by the selected transformation</returns>
    internal static string Transform(string input, string operation)
    {
        var action = operation switch
        {
            "json" => TextAction.FormatJson,
            "encode" => TextAction.UrlEncode,
            "decode" => TextAction.UrlDecode,
            "number" => TextAction.NumberLines,
            "snake" => TextAction.SnakeCase,
            "camel" => TextAction.CamelCase,
            "pascal" => TextAction.PascalCase,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        if (TextActions.TryApply(input, action, out var text))
        {
            return text;
        }
        if (action == TextAction.FormatJson)
        {
            throw new JsonException();
        }
        throw new ArgumentException("Invalid input for the selected action.", nameof(input));
    }

    /// <summary>Applies the editing guard during asynchronous draft operations.</summary>
    /// <param name="busy">Whether a draft operation should temporarily lock editing and command buttons</param>
    private void SetBusy(bool busy)
    {
        _busy = busy;
        Editor.IsReadOnly = busy;
        UpdateControls();
        if (!busy)
        {
            Editor.Focus();
        }
    }

    /// <summary>Enables operations only while the current draft can accept them.</summary>
    private void UpdateControls()
    {
        ActionsButton.IsEnabled = SuggestedAction.IsEnabled = JoinButton.IsEnabled = !_busy;
        CopyButton.IsEnabled = !_busy && !string.IsNullOrEmpty(Editor.Text);
        UndoActionButton.IsEnabled = !_busy && _undo is { } entry && string.Equals(Editor.Text, entry.After, StringComparison.Ordinal);
    }

    /// <summary>Publishes the draft on explicit copy and leaves the editor open for retry after failure.</summary>
    /// <param name="sender">Copy button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        var text = Editor.Text;
        if (_busy || string.IsNullOrEmpty(text) || !CanCopyDraftText(text))
        {
            return;
        }
        var token = _closed.Token;
        SetBusy(true);
        try
        {
            await _clipboard.SetTextAsync(text, token);
            if (!token.IsCancellationRequested)
            {
                Close();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested)
            {
                Message.Text = _l10n["screenshot.error.clipboard"];
                SetBusy(false);
            }
        }
    }

    /// <summary>Guards the text field's own copy and cut commands as well as the window button.</summary>
    /// <param name="sender">Draft editor requesting a copy or cut</param>
    /// <param name="e">Routed clipboard event that is marked handled when the selected text contains a NUL character</param>
    private void DraftClipboard_Storing(object? sender, RoutedEventArgs e)
    {
        if (!CanCopyDraftText(Editor.SelectedText))
        {
            e.Handled = true;
        }
    }

    /// <summary>Rejects embedded NUL at the clipboard boundary because Windows treats it as a terminator.</summary>
    /// <param name="text">Draft text or selected substring proposed for clipboard storage</param>
    /// <returns>Whether the text is free of embedded NUL characters</returns>
    private bool CanCopyDraftText(string? text)
    {
        if (text?.Contains('\0') != true)
        {
            return true;
        }

        Message.Text = _l10n["tools.copy.error.nul"];
        return false;
    }

    /// <summary>Dismisses the draft when Escape reaches the editor window.</summary>
    /// <param name="sender">Editor window receiving keyboard input</param>
    /// <param name="e">Key event checked for Escape and marked handled on dismissal</param>
    private void Editor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    /// <summary>Dismisses the draft and cancels pending work through the close handler.</summary>
    /// <param name="sender">Close button raising the event</param>
    /// <param name="e">Routed click notification</param>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
