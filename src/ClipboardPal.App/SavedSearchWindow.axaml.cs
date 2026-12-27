using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Shows, saves and removes named search conditions without accessing clipboard contents.</summary>
internal partial class SavedSearchWindow : Window
{
    private readonly SavedSearchCriteria _current;
    private readonly ILocalizationService _l10n;
    private readonly ISavedSearchStore _store;
    private readonly CancellationTokenSource _closed = new();
    private SavedSearchEntry? _deleteCandidate;
    private bool _initialized;
    private bool _libraryReady;
    private bool _busy = true;
    private bool _writing;
    private bool _shutdownRequested;
    private bool _escapeHeld;
    private bool _closeOnEscapeRelease;

    /// <summary>Opens the profile's collections with a rule captured from the active panel.</summary>
    public SavedSearchWindow(SavedSearchCriteria current, ILocalizationService l10n, ISavedSearchStore? store = null)
    {
        _current = current;
        _l10n = l10n;
        _store = store ?? new SavedSearchStore();
        InitializeComponent();
        Title = l10n["savedSearch.title"];
        LibraryLabel.Text = l10n["savedSearch.library"];
        CurrentLabel.Text = l10n["savedSearch.current"];
        NameLabel.Text = l10n["savedSearch.name"];
        PrivacyHint.Text = l10n["savedSearch.privacy"];
        SavedChoice.PlaceholderText = l10n["savedSearch.choose"];
        CurrentConditions.Text = Describe(current);
        ApplyButton.Content = l10n["savedSearch.apply"];
        DeleteButton.Content = ConfirmDeleteButton.Content = l10n["templates.delete"];
        SaveButton.Content = l10n["savedSearch.save"];
        CancelDeleteButton.Content = l10n["dialog.cancel"];
        CloseButton.Content = l10n["hint.close"];
        RuleName.MaxLength = SavedSearchStore.MaxNameLength;
        AutomationProperties.SetLabeledBy(RuleName, NameLabel);
        AutomationProperties.SetLabeledBy(SavedChoice, LibraryLabel);
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, Window_KeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += Window_Deactivated;
        _initialized = true;
        UpdateButtons();
    }

    /// <summary>Loads the library without presenting any unfinished operation as saved.</summary>
    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_shutdownRequested)
        {
            return;
        }
        // The name and selection fields can both be disabled when the library or query is empty.
        // Give Escape a live route immediately, including while storage is being read.
        CloseButton.Focus();
        await RunAsync(cancellationToken => _store.LoadAsync(cancellationToken), savedName: null, "savedSearch.empty");
        if (IsVisible)
        {
            if (RuleName.IsEnabled)
            {
                RuleName.Focus();
            }
            else if (SavedChoice.IsEnabled)
            {
                SavedChoice.Focus();
            }
        }
    }

    /// <summary>Stops input at application exit. Reads can be abandoned, but a confirmed edit owns its deadline.</summary>
    internal void CloseForShutdown()
    {
        if (_shutdownRequested)
        {
            return;
        }
        _shutdownRequested = true;
        IsEnabled = false;
        Close();
    }

    /// <summary>Defers all close requests during shutdown until the pending mutation settles.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_shutdownRequested && _writing)
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    /// <summary>Cancels unfinished reads and user-dismissed operations before the owner can start another dialog.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _closed.Cancel();
        _closed.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Updates the library from a completed operation, or keeps the current editor state on failure.</summary>
    private async Task RunAsync(Func<CancellationToken, Task<SavedSearchResult>> operation, string? savedName,
        string successKey, bool write = false)
    {
        if (_shutdownRequested)
        {
            return;
        }
        _busy = true;
        _writing = write;
        UpdateButtons();
        LibraryStatus.Text = _l10n["savedSearch.working"];
        var closed = _closed.Token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(closed);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var result = await operation(deadline.Token);
            if (closed.IsCancellationRequested || _shutdownRequested)
            {
                return;
            }
            if (result.Status != SavedSearchStatus.Success)
            {
                LibraryStatus.Text = _l10n[StatusKey(result.Status)];
                return;
            }
            _libraryReady = true;
            SavedChoice.ItemsSource = result.Entries;
            SavedChoice.SelectedItem = result.Entries.FirstOrDefault(entry => entry.Name == savedName);
            if (savedName is not null)
            {
                RuleName.Text = string.Empty;
            }
            LibraryStatus.Text = successKey != "savedSearch.empty" || result.Entries.Count == 0 ? _l10n[successKey] : null;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            if (!closed.IsCancellationRequested)
            {
                LibraryStatus.Text = _l10n["savedSearch.unavailable"];
            }
        }
        finally
        {
            _writing = false;
            if (_shutdownRequested && !closed.IsCancellationRequested)
            {
                Close();
            }
            else if (!closed.IsCancellationRequested)
            {
                _busy = false;
                UpdateButtons();
            }
        }
    }

    /// <summary>Reports a library problem without exposing file names or query contents.</summary>
    private static string StatusKey(SavedSearchStatus status) => status switch
    {
        SavedSearchStatus.Conflict => "savedSearch.conflict",
        SavedSearchStatus.DuplicateName => "savedSearch.duplicate",
        SavedSearchStatus.InvalidRule => "savedSearch.invalid",
        SavedSearchStatus.Full => "savedSearch.full",
        _ => "savedSearch.unavailable"
    };

    /// <summary>Turns the space and effective search settings into human-readable conditions.</summary>
    private string Describe(SavedSearchCriteria criteria)
    {
        var space = _l10n[criteria.Space switch
        {
            PanelSpace.Queue => "tab.queue",
            PanelSpace.Trash => "tab.trash",
            _ => "tab.history"
        }];
        var fields = new List<string> { $"{_l10n["savedSearch.space"]} · {space}" };
        if (!string.IsNullOrWhiteSpace(criteria.Text))
        {
            var mode = _l10n[criteria.UseRegex ? "savedSearch.regex" : "savedSearch.query"];
            fields.Add($"{mode} · {criteria.Text}");
            fields.Add(_l10n[criteria.CaseSensitive ? "savedSearch.case" : "savedSearch.ignoreCase"]);
        }
        if (!string.IsNullOrWhiteSpace(criteria.Source))
        {
            fields.Add($"{_l10n["filters.source"]} · {criteria.Source}");
        }
        if (criteria.Type is { } type)
        {
            fields.Add(_l10n[type == ClipItemType.Image ? "type.image" : "type.text"]);
        }
        if (criteria.TodayOnly)
        {
            fields.Add(_l10n["filters.today"]);
        }
        if (criteria.PinnedOnly)
        {
            fields.Add(_l10n["filters.pinned"]);
        }
        if (!criteria.HasConditions)
        {
            fields.Add(_l10n["savedSearch.noConditions"]);
        }
        return string.Join('\n', fields);
    }

    /// <summary>Synchronizes available actions with library state, name validity and delete confirmation.</summary>
    private void UpdateButtons()
    {
        if (!_initialized)
        {
            return;
        }
        var selected = SavedChoice.SelectedItem as SavedSearchEntry;
        var canEdit = _libraryReady && !_busy && _deleteCandidate is null;
        SavedChoice.IsEnabled = canEdit && SavedChoice.Items.Count > 0;
        SavedConditions.Text = selected is null ? null : Describe(selected.Criteria);
        ApplyButton.IsEnabled = DeleteButton.IsEnabled = canEdit && selected is not null;
        RuleName.IsEnabled = canEdit && SavedSearchStore.CanSaveCriteria(_current);
        SaveButton.IsEnabled = RuleName.IsEnabled && SavedSearchStore.IsValidName(RuleName.Text?.Trim());
        DeletePrompt.IsVisible = _deleteCandidate is not null;
        ConfirmDeleteButton.IsEnabled = CancelDeleteButton.IsEnabled = !_busy && DeletePrompt.IsVisible;
    }

    /// <summary>Updates actions and conditions after selecting a stored definition.</summary>
    private void Saved_Changed(object? sender, SelectionChangedEventArgs e) => UpdateButtons();

    /// <summary>Updates save availability as the name changes.</summary>
    private void Name_Changing(object? sender, TextChangingEventArgs e) => UpdateButtons();

    /// <summary>Confirms saving the name and displayed current conditions in the profile.</summary>
    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        if (!SaveButton.IsEnabled || RuleName.Text?.Trim() is not { } name)
        {
            return;
        }
        await RunAsync(token => _store.SaveAsync(new SavedSearchEntry(name, _current), token), name,
            "savedSearch.saved", write: true);
    }

    /// <summary>Returns the selected rule to the panel without changing the saved library.</summary>
    private void Apply_Click(object? sender, RoutedEventArgs e)
    {
        if (ApplyButton.IsEnabled && SavedChoice.SelectedItem is SavedSearchEntry entry)
        {
            Close(entry.Criteria);
        }
    }

    /// <summary>Asks before removing the exact definition currently selected.</summary>
    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (DeleteButton.IsEnabled && SavedChoice.SelectedItem is SavedSearchEntry entry)
        {
            _deleteCandidate = entry;
            DeleteQuestion.Text = string.Format(_l10n["savedSearch.deleteConfirm"], entry.Name);
            UpdateButtons();
            CancelDeleteButton.Focus();
        }
    }

    /// <summary>Discards the delete prompt without changing the definition.</summary>
    private void CancelDelete_Click(object? sender, RoutedEventArgs e) => CancelDelete();

    /// <summary>Returns focus and access to the unchanged selection.</summary>
    private void CancelDelete()
    {
        _deleteCandidate = null;
        UpdateButtons();
        SavedChoice.Focus();
    }

    /// <summary>Deletes an explicitly confirmed definition without acting on matching cards.</summary>
    private async void ConfirmDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (!ConfirmDeleteButton.IsEnabled || _deleteCandidate is not { } entry)
        {
            return;
        }
        _deleteCandidate = null;
        await RunAsync(token => _store.DeleteAsync(entry, token), savedName: null, "savedSearch.deleted", write: true);
    }

    /// <summary>Closes the manager without applying a saved rule.</summary>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Handles Escape after leaving a composition or the combo box's own popup to its editor.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }
        if (_escapeHeld)
        {
            e.Handled = true;
            return;
        }
        _escapeHeld = true;
        if (SavedChoice.IsDropDownOpen || IsNameComposing())
        {
            return;
        }
        e.Handled = true;
        if (_deleteCandidate is not null)
        {
            CancelDelete();
        }
        else
        {
            _closeOnEscapeRelease = true;
        }
    }

    /// <summary>Returns focus only on release so auto-repeat cannot dismiss the owner in the same gesture.</summary>
    private void Window_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }
        _escapeHeld = false;
        if (_closeOnEscapeRelease)
        {
            _closeOnEscapeRelease = false;
            e.Handled = true;
            Close();
        }
    }

    /// <summary>Forgets a physical key release that may be delivered to another application.</summary>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _escapeHeld = false;
        _closeOnEscapeRelease = false;
    }

    /// <summary>Checks whether the name field owns an unfinished input method composition.</summary>
    private bool IsNameComposing() => RuleName.IsFocused && RuleName.GetVisualDescendants()
        .OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));

    /// <summary>Keeps private draft contents outside the monitored clipboard.</summary>
    private static void KeepDraftPrivate(object? sender, RoutedEventArgs e) => e.Handled = true;
}
