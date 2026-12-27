using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Edits reusable template definitions and previews a private, disposable fill session.</summary>
internal partial class ClipTemplatesWindow : Window
{
    private readonly string? _selectedText;
    private readonly ILocalizationService _l10n;
    private readonly IClipboardWatcher _clipboard;
    private readonly IClipTemplateStore _store;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ClipTemplateEntry> _saved = [];
    private IReadOnlyList<string> _fieldNames = [];
    private ClipTemplateEntry? _original;
    private ClipTemplate? _template;
    private ClipTemplatePreview _preview = new(string.Empty, ClipTemplateIssue.Empty);
    private ClipTemplateIssue _parseIssue;
    private bool _updating = true;
    private bool _deletePending;
    private bool _copying;
    private bool _loading = true;
    private bool _writingLibrary;

    private bool EditorBusy => _loading || _writingLibrary || _copying;

    /// <summary>Opens the profile's template library and uses a snapshot of the panel's selected text.</summary>
    public ClipTemplatesWindow(string? selectedText, ILocalizationService l10n, IClipboardWatcher clipboard,
        IClipTemplateStore? store = null, TimeProvider? clock = null)
    {
        _selectedText = selectedText;
        _l10n = l10n;
        _clipboard = clipboard;
        _store = store ?? new ClipTemplateStore();
        _clock = clock ?? TimeProvider.System;
        InitializeComponent();
        Title = l10n["templates.title"];
        LibraryLabel.Text = l10n["templates.library"];
        SavedChoice.PlaceholderText = l10n["templates.unsaved"];
        NameLabel.Text = l10n["templates.name"];
        BodyLabel.Text = l10n["templates.body"];
        PreviewLabel.Text = l10n["templates.preview"];
        AutomationProperties.SetLabeledBy(SavedChoice, LibraryLabel);
        AutomationProperties.SetLabeledBy(TemplateName, NameLabel);
        AutomationProperties.SetLabeledBy(TemplateBody, BodyLabel);
        AutomationProperties.SetLabeledBy(PreviewText, PreviewLabel);
        AutomationProperties.SetHelpText(TemplateBody, l10n["templates.syntax"]);
        TemplateName.MaxLength = ClipTemplateStore.MaxNameLength;
        TemplateBody.MaxLength = ClipTemplate.MaxBodyLength;
        SyntaxHint.Text = l10n["templates.syntax"];
        NewButton.Content = l10n["templates.new"];
        SaveButton.Content = l10n["templates.save"];
        DeleteButton.Content = ConfirmDeleteButton.Content = l10n["templates.delete"];
        CancelButton.Content = CancelDeleteButton.Content = l10n["dialog.cancel"];
        CopyButton.Content = l10n["templates.copy"];
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);

        ShowLibraryMessage("templates.library.loading");
        UpdateButtons();
    }

    /// <summary>Loads the library in the background and publishes the initial draft while the window is open.</summary>
    protected override async void OnOpened(EventArgs e)
    {
        var token = _closed.Token;
        base.OnOpened(e);
        try
        {
            var result = await Task.Run(() => _store.Load(token), token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            var first = result.Entries.FirstOrDefault();
            ApplyLibrary(result.Entries, first);
            var example = result.Status == ClipTemplateStoreStatus.Success && first is null
                ? new ClipTemplateEntry(_l10n["templates.example.name"], _l10n["templates.example.body"])
                : null;
            SetDraft(first, example);
            ShowLibraryMessage(result.Status == ClipTemplateStoreStatus.Success ? null : "templates.library.error");
            _loading = false;
            UpdateButtons();
            TemplateBody.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    /// <summary>Requests cancellation and keeps the editor alive until a pending write releases its file handles.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_writingLibrary)
        {
            e.Cancel = true;
            _closed.Cancel();
        }
        base.OnClosing(e);
    }

    /// <summary>Cancels pending library reads and clipboard waits when the editor closes.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        _closed.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Refreshes the choices using definition names while preserving the requested selection.</summary>
    private void ApplyLibrary(IReadOnlyList<ClipTemplateEntry> entries, ClipTemplateEntry? selected)
    {
        _updating = true;
        _saved = entries;
        SavedChoice.ItemsSource = entries.Select(entry => entry.Name).ToArray();
        SavedChoice.SelectedItem = selected?.Name;
        _updating = false;
    }

    /// <summary>Opens a saved definition or an unsaved draft with fresh input fields.</summary>
    private void SetDraft(ClipTemplateEntry? original, ClipTemplateEntry? draft = null)
    {
        _updating = true;
        _original = original;
        _values.Clear();
        _fieldNames = [];
        Fields.Children.Clear();
        TemplateName.Text = (draft ?? original)?.Name ?? string.Empty;
        TemplateBody.Text = (draft ?? original)?.Body ?? string.Empty;
        _updating = false;
        ParseDraft();
    }

    /// <summary>Revalidates the draft and keeps input values in memory while its syntax is edited.</summary>
    private void ParseDraft()
    {
        _parseIssue = ClipTemplate.Parse(TemplateBody.Text, out _template);
        if (_template is { } template && !_fieldNames.SequenceEqual(template.Fields))
        {
            foreach (var removed in _fieldNames.Except(template.Fields, StringComparer.OrdinalIgnoreCase))
            {
                _values.Remove(removed);
            }
            Fields.Children.Clear();
            foreach (var name in template.Fields)
            {
                AddField(name);
            }
            _fieldNames = template.Fields;
        }
        Fields.IsVisible = _template is { Fields.Count: > 0 };
        RenderPreview();
    }

    /// <summary>Creates a labeled field that can update only this window's preview.</summary>
    private void AddField(string name)
    {
        var label = new TextBlock { Text = name };
        var input = new TextBox
        {
            Text = _values.GetValueOrDefault(name),
            MaxLength = 4096,
            MaxHeight = 100,
            AcceptsReturn = true,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        AutomationProperties.SetLabeledBy(input, label);
        input.CopyingToClipboard += KeepDraftPrivate;
        input.CuttingToClipboard += KeepDraftPrivate;
        input.TextChanging += (_, _) =>
        {
            _values[name] = input.Text ?? string.Empty;
            RenderPreview();
        };
        Fields.Children.Add(new StackPanel { Spacing = 4, Children = { label, input } });
    }

    /// <summary>Updates the exact visible text and the reason it can or cannot be copied.</summary>
    private void RenderPreview()
    {
        _preview = _template?.Render(_values, _clock.GetLocalNow(), _selectedText) ?? new(string.Empty, _parseIssue);
        PreviewText.Text = _preview.Text;
        PreviewMessage.Text = _l10n[_preview.Issue switch
        {
            ClipTemplateIssue.Empty => "templates.empty",
            ClipTemplateIssue.Syntax => "templates.invalid",
            ClipTemplateIssue.TooLarge => "templates.tooLarge",
            ClipTemplateIssue.TooManyFields => "templates.tooManyFields",
            ClipTemplateIssue.MissingValue => "templates.missingValue",
            ClipTemplateIssue.MissingClip => "templates.missingClip",
            _ => "templates.ready"
        }];
        UpdateButtons();
    }

    /// <summary>Updates the actions available in the editor and in the delete confirmation.</summary>
    private void UpdateButtons()
    {
        LibraryEditor.IsVisible = !_deletePending;
        LibraryEditor.IsEnabled = !EditorBusy;
        DeletePrompt.IsVisible = _deletePending;
        SavedChoice.IsEnabled = _saved.Count > 0;
        SaveButton.IsEnabled = _template is not null && ClipTemplateStore.IsValidName(TemplateName.Text?.Trim());
        DeleteButton.IsEnabled = _original is not null;
        CopyButton.IsEnabled = !EditorBusy && !_deletePending && _preview.Issue == ClipTemplateIssue.None;
    }

    /// <summary>Shows the outcome of a library action independently of preview validation.</summary>
    private void ShowLibraryMessage(string? resource)
    {
        LibraryMessage.Text = resource is null ? null : _l10n[resource];
        LibraryMessage.IsVisible = resource is not null;
    }

    /// <summary>Displays a bounded status for an operation that could not update the library.</summary>
    private void ShowLibraryError(ClipTemplateStoreStatus status) => ShowLibraryMessage(status switch
    {
        ClipTemplateStoreStatus.DuplicateName => "templates.library.duplicate",
        ClipTemplateStoreStatus.Conflict => "templates.library.conflict",
        ClipTemplateStoreStatus.Full => "templates.library.full",
        ClipTemplateStoreStatus.InvalidTemplate => "templates.invalid",
        _ => "templates.library.error"
    });

    /// <summary>Serializes a window's library edits and acknowledges them only while the editor is alive.</summary>
    private async Task RunLibraryWriteAsync(Func<CancellationToken, ClipTemplateStoreResult> operation,
        Action<ClipTemplateStoreResult> applyResult)
    {
        var token = _closed.Token;
        _writingLibrary = true;
        ShowLibraryMessage("templates.library.updating");
        UpdateButtons();
        try
        {
            var result = await Task.Run(() => operation(token), token);
            if (!token.IsCancellationRequested)
            {
                applyResult(result);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _writingLibrary = false;
            if (!token.IsCancellationRequested)
            {
                UpdateButtons();
            }
            else if (IsVisible)
            {
                Close();
            }
        }
    }

    /// <summary>Loads the chosen definition with empty transient inputs.</summary>
    private void Saved_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (!_updating && !EditorBusy && SavedChoice.SelectedIndex >= 0 && SavedChoice.SelectedIndex < _saved.Count)
        {
            SetDraft(_saved[SavedChoice.SelectedIndex]);
            ShowLibraryMessage(null);
        }
    }

    /// <summary>Reevaluates whether the edited name can be saved.</summary>
    private void Name_Changing(object? sender, TextChangingEventArgs e)
    {
        if (!_updating)
        {
            UpdateButtons();
        }
    }

    /// <summary>Updates the current field list and preview before Avalonia renders the change.</summary>
    private void Body_Changing(object? sender, TextChangingEventArgs e)
    {
        if (!_updating)
        {
            ParseDraft();
        }
    }

    /// <summary>Starts a fresh draft without writing to the profile.</summary>
    private void New_Click(object? sender, RoutedEventArgs e)
    {
        if (EditorBusy || _deletePending)
        {
            return;
        }
        SavedChoice.SelectedIndex = -1;
        SetDraft(null);
        ShowLibraryMessage(null);
        TemplateName.Focus();
    }

    /// <summary>Saves only the name and body while keeping current inputs in the window.</summary>
    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (EditorBusy || _deletePending || _template is null || TemplateName.Text?.Trim() is not { } name ||
            !ClipTemplateStore.IsValidName(name))
        {
            return;
        }
        var draft = new ClipTemplateEntry(name, TemplateBody.Text!);
        var original = _original;
        await RunLibraryWriteAsync(token => _store.Save(draft, original, token), result =>
        {
            if (result.Status != ClipTemplateStoreStatus.Success)
            {
                ShowLibraryError(result.Status);
                return;
            }
            _original = draft;
            TemplateName.Text = draft.Name;
            ApplyLibrary(result.Entries, draft);
            ShowLibraryMessage("templates.library.saved");
        });
    }

    /// <summary>Opens the confirmation without modifying the selected definition.</summary>
    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_original is null || EditorBusy || _deletePending)
        {
            return;
        }
        _deletePending = true;
        DeleteQuestion.Text = string.Format(CultureInfo.CurrentCulture, _l10n["templates.delete.confirm"], _original.Name);
        ShowLibraryMessage(null);
        UpdateButtons();
        CancelDeleteButton.Focus();
    }

    /// <summary>Dismisses deletion and focuses the original action.</summary>
    private void CancelDelete_Click(object? sender, RoutedEventArgs e) => CloseDeletePrompt();

    /// <summary>Returns to the unchanged draft after cancelling deletion.</summary>
    private void CloseDeletePrompt()
    {
        _deletePending = false;
        UpdateButtons();
        DeleteButton.Focus();
    }

    /// <summary>Deletes the selected saved definition only after the user confirms.</summary>
    private async void ConfirmDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (EditorBusy || !_deletePending || _original is not { } original)
        {
            return;
        }
        _deletePending = false;
        await RunLibraryWriteAsync(token => _store.Delete(original, token), result =>
        {
            if (result.Status != ClipTemplateStoreStatus.Success)
            {
                ShowLibraryError(result.Status);
                return;
            }
            var first = result.Entries.FirstOrDefault();
            ApplyLibrary(result.Entries, first);
            SetDraft(first);
            ShowLibraryMessage("templates.library.deleted");
        });
        if (IsVisible)
        {
            TemplateBody.Focus();
        }
    }

    /// <summary>Publishes the displayed preview through the application's guarded clipboard writer.</summary>
    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if (EditorBusy || _deletePending || _preview.Issue != ClipTemplateIssue.None)
        {
            return;
        }
        var token = _closed.Token;
        _copying = true;
        UpdateButtons();
        try
        {
            await _clipboard.SetTextAsync(PreviewText.Text!, token);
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
                _copying = false;
                UpdateButtons();
                PreviewMessage.Text = _l10n["screenshot.error.clipboard"];
            }
        }
    }

    /// <summary>Prevents the text inputs from publishing unconfirmed text through their built-in commands.</summary>
    private void KeepDraftPrivate(object? sender, RoutedEventArgs e) => e.Handled = true;

    /// <summary>Dismisses a confirmation before closing the editor on Escape.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SavedChoice.IsDropDownOpen)
        {
            return;
        }
        e.Handled = true;
        if (_deletePending)
        {
            CloseDeletePrompt();
        }
        else
        {
            Close();
        }
    }

    /// <summary>Closes the editor and discards any unconfirmed changes.</summary>
    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close();
}
