using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Edits one kind of named list and returns the definition explicitly opened by the user.</summary>
internal partial class ClipCollectionsWindow : Window
{
    private enum EditMode { Browse, Create, Rename, Delete }

    private readonly Guid? _clipId;
    private readonly Guid? _activeListId;
    private readonly ClipListKind _kind;
    private readonly ILocalizationService _localization;
    private readonly IClipListStore _store;
    private readonly CancellationTokenSource _lifetime = new();
    private EditMode _mode;
    private ClipList? _editTarget;
    private Key? _pendingKey;
    private Guid? _openOnKeyRelease;
    private bool _saveOnKeyRelease;
    private bool _initialized;
    private bool _busy;
    private bool _writing;
    private bool _closeRequested;
    private bool _shutdownRequested;
    private bool _reloadRequired = true;

    /// <summary>Uses the live card and active list selected when the panel opened this dialog.</summary>
    internal ClipCollectionsWindow(Guid? clipId, Guid? activeCollectionId, ILocalizationService localization,
        IClipListStore? store = null, ClipListKind kind = ClipListKind.Collection)
    {
        _clipId = clipId;
        _activeListId = activeCollectionId;
        _kind = kind;
        _localization = localization;
        _store = store ?? new ClipListStore();
        InitializeComponent();

        Title = LibraryLabel.Text = ListText("title");
        NewLabel.Text = ListText("new");
        AutomationProperties.SetName(NewButton, NewLabel.Text);
        EmptyLabel.Text = ListText("empty");
        OpenButton.Content = localization["clipList.open"];
        var rename = localization["clipList.rename"];
        var delete = ListText("delete");
        ToolTip.SetTip(RenameButton, rename);
        ToolTip.SetTip(DeleteButton, delete);
        AutomationProperties.SetName(RenameButton, rename);
        AutomationProperties.SetName(DeleteButton, delete);
        DeleteHeading.Text = delete;
        ConfirmDeleteButton.Content = delete;
        CollectionName.Watermark = ListText("name");
        IncludeCardLabel.Text = localization["clipList.add"];
        CancelEditButton.Content = CancelDeleteButton.Content = localization["dialog.cancel"];
        ReloadButton.Content = ListText("reload");
        CloseButton.Content = localization["hint.close"];
        CollectionName.MaxLength = ClipListStore.MaxNameLength;
        AutomationProperties.SetLabeledBy(CollectionsList, LibraryLabel);
        AutomationProperties.SetName(CollectionName, CollectionName.Watermark);
        AutomationProperties.SetLabeledBy(IncludeCard, IncludeCardLabel);
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, Window_KeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += Window_Deactivated;
        _initialized = true;
        UpdateControls();
    }

    /// <summary>Gets the complete last successful storage snapshot, including other list kinds.</summary>
    internal IReadOnlyList<ClipList>? LoadedLists { get; private set; }

    /// <summary>Indicates that the panel must refresh named queue definitions before using them again.</summary>
    internal bool RequiresQueueReview { get; private set; }

    private ClipList? Selected => CollectionsList.SelectedItem is ClipList list && list.Kind == _kind ? list : null;
    private bool CanInteract => !_busy && !_shutdownRequested;
    private bool CanBrowse => CanInteract && !_reloadRequired && _mode == EditMode.Browse;

    /// <summary>Resolves wording that depends on the kind of list this dialog is editing.</summary>
    private string ListText(string key) =>
        _localization[_kind == ClipListKind.Queue ? $"clipList.queue.{key}" : $"clipList.{key}"];

    /// <summary>Fits the editor to the current display and reads the library away from the dispatcher.</summary>
    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (_shutdownRequested)
        {
            return;
        }
        if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } screen)
        {
            MaxWidth = Math.Max(MinWidth, screen.WorkingArea.Width / screen.Scaling - 32);
            MaxHeight = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling - 32);
            Width = Math.Min(Width, MaxWidth);
            Height = Math.Min(Height, MaxHeight);
        }
        await LoadAsync(_activeListId);
    }

    /// <summary>Stops input while giving an already submitted write its remaining storage deadline.</summary>
    internal void CloseForShutdown()
    {
        if (_shutdownRequested)
        {
            return;
        }
        _shutdownRequested = true;
        if (!_closeRequested)
        {
            Close();
        }
    }

    /// <summary>Waits for an active request's final storage outcome before closing the editor.</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_busy)
        {
            e.Cancel = true;
        }
        base.OnClosing(e);
        if (_busy && !_closeRequested)
        {
            _closeRequested = true;
            CloseButton.IsEnabled = false;
            SetStatus(_localization["clipList.closing"]);
            if (!_shutdownRequested || !_writing)
            {
                _lifetime.Cancel();
            }
        }
    }

    /// <summary>Releases the editor's cancellation source after closing.</summary>
    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    /// <summary>Loads the current definitions before allowing edits.</summary>
    private Task LoadAsync(Guid? selectedId) => RunAsync(_store.LoadAsync, selectedId, write: false);

    /// <summary>Runs a single request and publishes only snapshots the store has confirmed.</summary>
    private async Task RunAsync(Func<CancellationToken, Task<ClipListResult>> operation, Guid? selectedId,
        bool write, string? successKey = null)
    {
        if (!CanInteract)
        {
            return;
        }
        _busy = true;
        _writing = write;
        UpdateControls();
        CloseButton.Focus();
        SetStatus(write ? _localization["clipList.saving"] : ListText("loading"));

        var lifetime = _lifetime.Token;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        ClipListResult? result = null;
        var cancelledByClose = false;
        try
        {
            result = await operation(deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            cancelledByClose = lifetime.IsCancellationRequested;
        }
        catch (Exception)
        {
            // Storage failures must not disclose names, file paths or system diagnostics.
        }

        _busy = false;
        _writing = false;
        if (result is { Status: ClipListStatus.Success })
        {
            LoadedLists = result.Lists;
            if (!write)
            {
                RequiresQueueReview = false;
            }
        }
        else if (_kind == ClipListKind.Queue && (result?.Status == ClipListStatus.Conflict || (!write && !cancelledByClose)))
        {
            RequiresQueueReview = true;
        }
        if (_closeRequested)
        {
            Close();
            return;
        }
        if (lifetime.IsCancellationRequested)
        {
            return;
        }

        if (result is { Status: ClipListStatus.Success })
        {
            _reloadRequired = false;
            _mode = EditMode.Browse;
            _editTarget = null;
            var lists = result.Lists.Where(list => list.Kind == _kind).ToArray();
            CollectionsList.ItemsSource = lists;
            CollectionsList.SelectedItem = lists.FirstOrDefault(list => list.Id == selectedId) ?? lists.FirstOrDefault();
            SetStatus(successKey is null ? null : ListText(successKey));
        }
        else
        {
            _reloadRequired = !write || result?.Status == ClipListStatus.Conflict;
            SetStatus(ListText(result?.Status switch
            {
                ClipListStatus.Conflict => "conflict",
                ClipListStatus.Invalid => "invalid",
                ClipListStatus.Full => "full",
                ClipListStatus.DuplicateName => "duplicate",
                _ => write ? "saveError" : "loadError"
            }), error: true);
        }

        UpdateControls();
        RestoreFocus();
    }

    /// <summary>Restores keyboard navigation to the first relevant action after a request.</summary>
    private void RestoreFocus()
    {
        // The text box enters the visual tree through a newly shown ScrollViewer's template.
        // Materialize the visible page before requesting keyboard focus.
        UpdateLayout();
        if (ReloadButton.IsVisible)
        {
            ReloadButton.Focus();
        }
        else if (NameEditor.IsVisible)
        {
            CollectionName.Focus();
        }
        else if (DeletePrompt.IsVisible)
        {
            CancelDeleteButton.Focus();
        }
        else if (CollectionsList.IsEnabled)
        {
            CollectionsList.Focus(NavigationMethod.Tab);
        }
        else
        {
            NewButton.Focus();
        }
    }

    /// <summary>Updates the live status while leaving room for wrapped translations.</summary>
    private void SetStatus(string? message, bool error = false)
    {
        LibraryStatus.Classes.Set("error", error);
        LibraryStatus.Text = message;
        LibraryStatus.IsVisible = message is not null;
    }

    /// <summary>Shows only actions valid for the current snapshot and edit mode.</summary>
    private void UpdateControls()
    {
        if (!_initialized)
        {
            return;
        }

        var selected = Selected;
        var hasCollections = CollectionsList.Items.Count != 0;
        LibraryPanel.IsVisible = NewButton.IsVisible = _mode == EditMode.Browse;
        CollectionsList.IsVisible = hasCollections;
        EmptyLabel.IsVisible = !hasCollections && !_reloadRequired;
        CollectionsList.IsEnabled = CanBrowse && hasCollections;
        CollectionActions.IsVisible = hasCollections;
        NewButton.IsEnabled = CanBrowse;
        OpenButton.IsEnabled = RenameButton.IsEnabled = DeleteButton.IsEnabled = CanBrowse && selected is not null;

        ToggleCardButton.IsVisible = _clipId.HasValue;
        ToggleCardButton.IsEnabled = ToggleCardButton.IsVisible && OpenButton.IsEnabled;
        var hasCard = _clipId is { } clip && selected?.ItemIds.Contains(clip) == true;
        var membership = ListText(hasCard ? "removeSelected" : "add");
        MembershipLabel.Text = membership;
        AutomationProperties.SetName(ToggleCardButton, membership);

        var canCommit = CanInteract && !_reloadRequired;
        var creating = _mode == EditMode.Create;
        NameEditor.IsVisible = creating || _mode == EditMode.Rename;
        NameHeading.Text = creating ? ListText("new") : _localization["clipList.rename"];
        CollectionName.IsEnabled = canCommit;
        IncludeCard.IsVisible = creating && _clipId.HasValue;
        IncludeCard.IsEnabled = canCommit;
        SaveButton.Content = _localization[creating ? "clipList.create" : "clipList.saveName"];
        var draftName = CollectionName.Text?.Trim();
        SaveButton.IsEnabled = NameEditor.IsVisible && canCommit && ClipListStore.IsValidName(draftName) &&
                               !string.Equals(_editTarget?.Name, draftName, StringComparison.Ordinal);
        CancelEditButton.IsEnabled = CanInteract;

        DeletePrompt.IsVisible = _mode == EditMode.Delete;
        ConfirmDeleteButton.IsEnabled = DeletePrompt.IsVisible && canCommit;
        CancelDeleteButton.IsEnabled = CanInteract;
        ReloadButton.IsVisible = CanInteract && _reloadRequired;
    }

    /// <summary>Refreshes actions for the chosen list.</summary>
    private void Collection_Changed(object? sender, SelectionChangedEventArgs e) => UpdateControls();

    /// <summary>Refreshes validation before rendering an edited name.</summary>
    private void Name_Changing(object? sender, TextChangingEventArgs e) => UpdateControls();

    /// <summary>Opens the local name editor before creating a list.</summary>
    private void New_Click(object? sender, RoutedEventArgs e)
    {
        if (CanBrowse)
        {
            EditName(null);
        }
    }

    /// <summary>Opens the local name editor with the chosen list's existing name.</summary>
    private void Rename_Click(object? sender, RoutedEventArgs e)
    {
        if (CanBrowse && Selected is { } selected)
        {
            EditName(selected);
        }
    }

    /// <summary>Captures the definition against which an explicit save will be checked.</summary>
    private void EditName(ClipList? target)
    {
        _saveOnKeyRelease = false;
        _mode = target is null ? EditMode.Create : EditMode.Rename;
        _editTarget = target;
        CollectionName.Text = target?.Name;
        IncludeCard.IsChecked = false;
        SetStatus(null);
        UpdateControls();
        RestoreFocus();
        CollectionName.SelectAll();
    }

    /// <summary>Submits the name draft from the save button.</summary>
    private async void Save_Click(object? sender, RoutedEventArgs e) => await SaveNameAsync();

    /// <summary>Saves the name and includes the selected card at creation if the option was checked.</summary>
    private async Task SaveNameAsync()
    {
        if (!SaveButton.IsEnabled || CollectionName.Text?.Trim() is not { } name)
        {
            return;
        }

        var expected = _editTarget;
        var replacement = expected is null
            ? new ClipList(Guid.NewGuid(), name, _kind,
                IncludeCard.IsChecked == true && _clipId is { } clip ? [clip] : [])
            : expected with { Name = name };
        await RunAsync(token => _store.SaveAsync(expected, replacement, token), replacement.Id, write: true,
            expected is null ? "created" : "renamed");
    }

    /// <summary>Appends the selected card or removes its reference while preserving the order of the other cards.</summary>
    private async void ToggleCard_Click(object? sender, RoutedEventArgs e)
    {
        if (!ToggleCardButton.IsEnabled || _clipId is not { } clip || Selected is not { } selected)
        {
            return;
        }

        var remove = selected.ItemIds.Contains(clip);
        Guid[] itemIds = remove ? selected.ItemIds.Where(id => id != clip).ToArray() : [.. selected.ItemIds, clip];
        var replacement = selected with { ItemIds = itemIds };
        await RunAsync(token => _store.SaveAsync(selected, replacement, token), selected.Id, write: true,
            remove ? "removed" : "added");
    }

    /// <summary>Displays confirmation for the selected list before deleting it.</summary>
    private void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (!CanBrowse || Selected is not { } selected)
        {
            return;
        }

        _editTarget = selected;
        _mode = EditMode.Delete;
        DeleteQuestion.Text = string.Format(CultureInfo.CurrentCulture, ListText("deleteConfirm"), selected.Name);
        SetStatus(null);
        UpdateControls();
        RestoreFocus();
    }

    /// <summary>Removes the confirmed list definition and leaves its history cards untouched.</summary>
    private async void ConfirmDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (ConfirmDeleteButton.IsEnabled && _editTarget is { } expected)
        {
            await RunAsync(token => _store.DeleteAsync(expected, token), selectedId: null, write: true, "deleted");
        }
    }

    /// <summary>Dismisses a draft or confirmation without calling storage.</summary>
    private void CancelEdit_Click(object? sender, RoutedEventArgs e) => CancelEdit();

    /// <summary>Returns to the list selection while preserving the last successful snapshot.</summary>
    private void CancelEdit()
    {
        if (!CanInteract || _mode == EditMode.Browse)
        {
            return;
        }

        _editTarget = null;
        _mode = EditMode.Browse;
        if (!_reloadRequired)
        {
            SetStatus(null);
        }
        UpdateControls();
        RestoreFocus();
    }

    /// <summary>Re-reads the library after a failed read or concurrent update.</summary>
    private async void Reload_Click(object? sender, RoutedEventArgs e)
    {
        if (CanInteract && _reloadRequired)
        {
            await LoadAsync(Selected?.Id ?? _activeListId);
        }
    }

    /// <summary>Returns the selected definition for the panel to open.</summary>
    private void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (CanBrowse && Selected is { } selected)
        {
            Close(selected);
        }
    }

    /// <summary>Closes without requesting a new panel filter.</summary>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Leaves clipboard copy and cut unavailable for private draft names.</summary>
    private static void KeepDraftPrivate(object? sender, RoutedEventArgs e) => e.Handled = true;

    /// <summary>Arms Escape or Enter without allowing repeated key-down events to fall through to the panel.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_shutdownRequested || _pendingKey == e.Key)
        {
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Enter or Key.Escape) || e.KeyModifiers != KeyModifiers.None || IsNameComposing())
        {
            return;
        }
        if (e.Key == Key.Escape)
        {
            _pendingKey = e.Key;
            e.Handled = true;
        }
        else if (_kind == ClipListKind.Queue && NameEditor.IsVisible && CollectionName.IsFocused)
        {
            _pendingKey = e.Key;
            _saveOnKeyRelease = SaveButton.IsEnabled;
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && CanBrowse &&
                 (CollectionsList.IsFocused || CollectionsList.IsKeyboardFocusWithin || OpenButton.IsFocused))
        {
            _pendingKey = e.Key;
            _openOnKeyRelease = Selected?.Id;
            e.Handled = true;
        }
    }

    /// <summary>Commits the armed action after its release so the same gesture cannot act on the owner.</summary>
    private async void Window_KeyUp(object? sender, KeyEventArgs e)
    {
        if (_shutdownRequested)
        {
            e.Handled = true;
            return;
        }
        if (_pendingKey != e.Key)
        {
            return;
        }
        e.Handled = true;
        _pendingKey = null;
        var openId = _openOnKeyRelease;
        _openOnKeyRelease = null;
        var save = _saveOnKeyRelease;
        _saveOnKeyRelease = false;
        if (e.Key == Key.Escape)
        {
            if (!_busy && _mode != EditMode.Browse)
            {
                CancelEdit();
            }
            else
            {
                Close();
            }
        }
        else if (save && CollectionName.IsFocused && !IsNameComposing())
        {
            await SaveNameAsync();
        }
        else if (CanBrowse && Selected is { } selected && selected.Id == openId)
        {
            Close(selected);
        }
    }

    /// <summary>Clears gestures if their physical release is delivered to another application.</summary>
    private void Window_Deactivated(object? sender, EventArgs e)
    {
        _pendingKey = null;
        _openOnKeyRelease = null;
        _saveOnKeyRelease = false;
    }

    /// <summary>Lets the input method handle its unfinished composition before editor shortcuts.</summary>
    private bool IsNameComposing() => CollectionName.IsFocused && CollectionName.GetVisualDescendants()
        .OfType<TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));
}
