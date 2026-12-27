using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

/// <summary>Small platform checks XAML can bind to directly (e.g. hiding macOS-only buttons).</summary>
public static class PlatformInfo
{
    public static bool IsMacOS => OperatingSystem.IsMacOS();
    public static bool Mp4Configured => Platform.Mp4Encoder.ConfiguredPath is not null;
    public static bool NeedsMp4Configuration => !Mp4Configured;
}

internal partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _vm;
    internal TimeProvider PreviewClock { get; set; } = TimeProvider.System;
    private TabItem? _tabBeforeSearch;
    private bool _isFiltering;
    internal event Action? DiagnosticsRequested;

    /// <summary>The localized title measures first. Only show the decorative stack if it fits in the remaining space.</summary>
    /// <param name="sender">Section deck whose artwork space is being measured</param>
    /// <param name="args">Updated deck size used to decide whether artwork fits</param>
    private void SectionDeck_SizeChanged(object? sender, SizeChangedEventArgs args)
    {
        if (sender is ContentControl deck)
        {
            deck.Classes.Set("narrow", args.NewSize.Width < 112);
        }
    }

    /// <summary>Wrap whole options before the translated names become too narrow to scan.</summary>
    /// <param name="sender">Palette layout whose size changed</param>
    /// <param name="args">Updated width used to choose the number of theme columns</param>
    private void PaletteSizeChanged(object? sender, SizeChangedEventArgs args) =>
        ThemeChoices.Columns = args.NewSize.Width switch { < 321 => 2, < 428 => 3, < 642 => 4, _ => 6 };

    /// <summary>Fits the capture pairs into one or two columns when the viewport changes.</summary>
    /// <param name="sender">Capture grid whose arrangement may need to change</param>
    /// <param name="args">Updated grid width</param>
    private void CaptureColumnsChanged(object? sender, SizeChangedEventArgs args)
    {
        if (sender is Grid grid)
        {
            UpdateCaptureColumns(grid, args.NewSize.Width);
        }
    }

    /// <summary>Lets a single search result span the row and keeps long labels usable in compact mode.</summary>
    /// <param name="grid">Grid that holds two related capture settings</param>
    /// <param name="width">Available grid width in device-independent units</param>
    private static void UpdateCaptureColumns(Grid grid, double width)
    {
        var second = grid.Children[1];
        var showBoth = grid.Children[0].IsVisible && second.IsVisible;
        var sideBySide = showBoth && width >= 525;
        var columns = sideBySide ? 2 : 1;
        var rows = showBoth && !sideBySide ? 2 : 1;
        if (grid.ColumnDefinitions.Count != columns)
        {
            var wideColumns = grid.Classes.Contains("export-pair") ? "3*,2*" : "*,*";
            grid.ColumnDefinitions = new ColumnDefinitions(sideBySide ? wideColumns : "*");
        }
        if (grid.RowDefinitions.Count != rows)
        {
            grid.RowDefinitions = new RowDefinitions(rows == 2 ? "Auto,Auto" : "Auto");
        }
        Grid.SetColumn(second, columns - 1);
        Grid.SetRow(second, rows - 1);
    }

    /// <summary>Plays the success presentation inside settings without writing a file or touching the clipboard.</summary>
    /// <param name="sender">Control that requests a preview of the success effect</param>
    /// <param name="args">Routed click notification</param>
    private void PreviewEffect_Click(object? sender, RoutedEventArgs args)
    {
        if (PreviewFeedback.Content is null)
        {
            PreviewFeedback.Content = new FeedbackFlashView(FeedbackKind.Success, null, CompletePreview)
            {
                PlaybackClock = PreviewClock
            };
        }
    }

    /// <summary>Clears the completed preview if it still belongs to this window.</summary>
    /// <param name="view">Feedback view that completed its presentation</param>
    private void CompletePreview(FeedbackFlashView view)
    {
        if (ReferenceEquals(PreviewFeedback.Content, view))
        {
            PreviewFeedback.Content = null;
        }
    }

    /// <summary>Requests the local diagnostics window from the application.</summary>
    /// <param name="sender">Control that requests application diagnostics</param>
    /// <param name="e">Routed click notification</param>
    private void Diagnostics_Click(object? sender, RoutedEventArgs e) => DiagnosticsRequested?.Invoke();

    /// <summary>Connects all settings pages to the shared editor, including pages outside the selected tab.</summary>
    /// <param name="vm">View model shared by the settings pages and their confirmation dialogs</param>
    public SettingsWindow(SettingsViewModel vm)
        : this(vm, token => HistoryStorageUsage.MeasureAsync(AppDataPaths.Root, token))
    {
    }

    /// <summary>Connects the editor and its on-demand storage measurement to this window's lifetime.</summary>
    /// <param name="vm">View model shared by the settings pages and their confirmation dialogs</param>
    /// <param name="measureStorage">Asynchronous measurement used for the on-demand storage readout</param>
    /// <param name="storageMeasurementTimeout">Maximum time to wait for a storage measurement, or null to use the default</param>
    internal SettingsWindow(SettingsViewModel vm, Func<CancellationToken, Task<HistoryStorageUsage>> measureStorage,
        TimeSpan? storageMeasurementTimeout = null)
    {
        InitializeComponent();
        _vm = vm;
        _measureStorage = measureStorage;
        _storageMeasurementTimeout = storageMeasurementTimeout ?? TimeSpan.FromSeconds(10);
        DataContext = vm;
        foreach (var tab in SettingsTabs.Items.OfType<TabItem>())
        {
            if (tab.Content is Control page)
            {
                page.DataContext = vm;
            }
        }

        _vm.ConfirmAsync = ShowConfirmDialogAsync;
        _vm.ConfirmHistoryClearAsync = ConfirmHistoryClearAsync;
        _vm.ConfirmHistoryRetentionAsync = ConfirmHistoryRetentionAsync;
        if (_vm.History is { } history)
        {
            history.HistoryCleared += InvalidateStorageMeasurement;
        }
        _vm.Loc.PropertyChanged += OnLocalizationChanged;
        _vm.PropertyChanged += OnViewModelPropertyChanged;
        _vm.Settings.PropertyChanged += OnSettingsPropertyChanged;

        // Tunnel so Esc / outside-click cancel capture even when a child handles the event.
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, Window_PointerPressed, RoutingStrategies.Tunnel);

        if (ExcludePickButton.Flyout is Flyout flyout)
        {
            flyout.Opening += (_, _) => _vm.RefreshSourceAppChoices();
        }

        Closed += async (_, _) =>
        {
            _storageClosed = true;
            if (_vm.History is { } currentHistory)
            {
                currentHistory.HistoryCleared -= InvalidateStorageMeasurement;
            }
            _storageMeasurement?.Cancel();
            _historyTransfer?.Cancel();
            PreviewFeedback.Content = null;
            _vm.Loc.PropertyChanged -= OnLocalizationChanged;
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
            _vm.Settings.PropertyChanged -= OnSettingsPropertyChanged;
            _vm.CancelHotkeyCaptureCommand.Execute(null);
            _vm.CancelScreenshotHotkeyCaptureCommand.Execute(null);
            _vm.Detach();
            await _vm.SaveAsync();
        };
    }

    /// <summary>Restarts the section entrance only when the selected category changes.</summary>
    /// <param name="sender">Tab control whose category selection changed</param>
    /// <param name="e">Added and removed selections checked before playing the accent</param>
    private void SettingsTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (e.Source is not TabControl tabs || !ReferenceEquals(sender, tabs))
        {
            return;
        }

        tabs.Classes.Remove("section-arrival");
        if (_isFiltering && tabs.SelectedItem is TabItem { Content: ScrollViewer page })
        {
            page.ScrollToHome();
        }
        if (IsVisible && !Classes.Contains("reduced") && !_isFiltering
            && e.RemovedItems.Count > 0 && e.AddedItems.Count > 0)
        {
            tabs.Classes.Add("section-arrival");
        }
    }

    /// <summary>Discards the current entrance so enabling motion again starts from a settled state.</summary>
    /// <param name="sender">Settings model that raised the change notification</param>
    /// <param name="e">Changed setting checked for reduced panel motion</param>
    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppSettings.ReducePanelMotion) && _vm.Settings.ReducePanelMotion)
        {
            SettingsTabs.Classes.Remove("section-arrival");
        }
    }

    /// <summary>Updates search results as the user types.</summary>
    /// <param name="sender">Settings search field that raised the change notification</param>
    /// <param name="e">Text-change notification for the settings query</param>
    private void SettingsSearch_TextChanged(object? sender, TextChangedEventArgs e) =>
        ApplySettingsFilter(SettingsSearchBox.Text);

    /// <summary>Clears the query and returns focus to the search field.</summary>
    /// <param name="sender">Control that clears the settings query</param>
    /// <param name="e">Routed click notification</param>
    private void SettingsSearchClear_Click(object? sender, RoutedEventArgs e)
        => ClearSettingsQuery();

    /// <summary>Restores unfiltered navigation and focuses the search field.</summary>
    private void ClearSettingsQuery()
    {
        SettingsSearchBox.Text = string.Empty;
        SettingsSearchBox.Focus();
    }

    /// <summary>Matches localized settings across categories and restores the original category on clear.</summary>
    /// <param name="query">Search text split into words, or null to show all settings</param>
    private void ApplySettingsFilter(string? query)
    {
        var terms = query?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var filtering = terms.Length > 0;
        var clearing = !filtering && _isFiltering;
        if (filtering && !_isFiltering)
        {
            _tabBeforeSearch = SettingsTabs.SelectedItem as TabItem;
            _isFiltering = true;
            SettingsTabs.Classes.Add("filtering");
            SettingsTabs.Classes.Remove("section-arrival");
        }

        TabItem? firstMatch = null;
        foreach (var tab in SettingsTabs.Items.OfType<TabItem>())
        {
            tab.IsVisible = FilterTab(tab, terms);
            if (tab.IsVisible)
            {
                firstMatch ??= tab;
            }
        }

        SearchEmptyState.IsVisible = filtering && firstMatch is null;
        SearchNavigationHint.IsVisible = filtering && firstMatch is not null;
        SettingsTabs.IsVisible = !SearchEmptyState.IsVisible;
        if (clearing && _tabBeforeSearch is { } tabBeforeSearch)
        {
            SettingsTabs.SelectedItem = tabBeforeSearch;
            _tabBeforeSearch = null;
        }
        else if (SettingsTabs.SelectedItem is not TabItem { IsVisible: true })
        {
            SettingsTabs.SelectedItem = firstMatch;
        }

        _isFiltering = filtering;
        if (clearing)
        {
            SettingsTabs.Classes.Remove("filtering");
        }
        if (filtering && SettingsTabs.SelectedItem is TabItem { Content: ScrollViewer page })
        {
            page.ScrollToHome();
        }
        // Filtering can hide a parent without changing the preview's viewport or detaching it.
        PreviewScene.RefreshPlayback();
    }

    /// <summary>Finds matching settings and displays the heading and description for each matching group.</summary>
    /// <param name="tab">Settings category whose sections are being filtered</param>
    /// <param name="terms">Query words that a setting must match</param>
    /// <returns>True if at least one settings section is visible in the category</returns>
    private static bool FilterTab(TabItem tab, string[] terms)
    {
        if (tab.Content is not ScrollViewer { Content: Panel page })
        {
            return false;
        }

        var category = tab.Header is Control header ? CollectText(header) : string.Empty;
        var anyVisible = false;
        TextBlock? heading = null;
        var intros = new List<TextBlock>();

        foreach (var child in page.Children)
        {
            if (child is TextBlock title && title.Classes.Contains("section-title"))
            {
                heading = title;
                intros.Clear();
                continue;
            }

            if (child is not Border card || !card.Classes.Contains("section-card"))
            {
                if (child is TextBlock intro && intro.Classes.Contains("row-hint"))
                {
                    intros.Add(intro);
                }
                continue;
            }

            var context = $"{category} {heading?.Text} {string.Join(" ", intros.Select(t => t.Text))}";
            var cardVisible = FilterCard(card, context, terms);
            card.IsVisible = cardVisible;
            if (heading is not null)
            {
                heading.IsVisible = cardVisible;
            }
            foreach (var intro in intros)
            {
                intro.IsVisible = cardVisible;
            }

            anyVisible |= cardVisible;
            heading = null;
            intros.Clear();
        }

        return anyVisible;
    }

    /// <summary>Filters independent controls and keeps related labels and inputs visible as a unit.</summary>
    /// <param name="card">Section card containing one group or multiple independently searchable rows</param>
    /// <param name="context">Localized category, heading and introductory text shared by the rows</param>
    /// <param name="terms">Query words that the card or row must match</param>
    /// <returns>True if the card or at least one of its rows matches</returns>
    private static bool FilterCard(Border card, string context, string[] terms)
    {
        var pair = card.Child is Grid grid && grid.Classes.Contains("capture-pair") ? grid : null;
        var gallery = card.Child as UniformGrid;
        var rows = card.Child as StackPanel ?? (Panel?)pair ?? gallery;
        if ((card.Classes.Contains("settings-group") && gallery is null) || rows is null)
        {
            return Matches($"{context} {CollectText(card)}", terms);
        }

        var any = false;
        foreach (var row in rows.Children)
        {
            var visible = Matches($"{context} {CollectText(row)}", terms);
            row.IsVisible = visible;
            any |= visible;
        }
        if (pair is not null)
        {
            UpdateCaptureColumns(pair, pair.Bounds.Width);
        }
        return any;
    }

    /// <summary>Matches every search word with case- and accent-insensitive comparison.</summary>
    /// <param name="haystack">Combined localized setting labels and context searched for the query</param>
    /// <param name="terms">Words to find in the supplied text</param>
    /// <returns>True if every term appears, including when the query has no terms</returns>
    private static bool Matches(string haystack, string[] terms) =>
        terms.All(term => CultureInfo.CurrentCulture.CompareInfo.IndexOf(
            haystack, term, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0);

    /// <summary>Reads labels and choices, including the items of closed combo boxes and detached pages.</summary>
    /// <param name="control">Settings control whose searchable text is needed</param>
    /// <returns>Concatenated text from the control and its declared content</returns>
    private static string CollectText(Control control)
    {
        var text = new StringBuilder();
        CollectText(control, text);
        return text.ToString();
    }

    /// <summary>Walks declared settings content without depending on visual template realization.</summary>
    /// <param name="node">Current control or text value in the declared settings content</param>
    /// <param name="text">Buffer that accumulates searchable text</param>
    private static void CollectText(object? node, StringBuilder text)
    {
        switch (node)
        {
            case ThemeScene scene:
                // The illustration's localized name replaces its former on-screen caption.
                text.Append(AutomationProperties.GetName(scene)).Append(' ');
                break;
            case TextBlock { Text: { Length: > 0 } label }:
                text.Append(label).Append(' ');
                break;
            case string label:
                text.Append(label).Append(' ');
                break;
            case ContentControl content:
                CollectText(content.Content, text);
                break;
            case ItemsControl items:
                foreach (var item in items.Items)
                {
                    CollectText(item, text);
                }
                break;
            case Panel panel:
                foreach (var child in panel.Children)
                {
                    CollectText(child, text);
                }
                break;
            case Decorator decorator:
                CollectText(decorator.Child, text);
                break;
        }
    }

    /// <summary>Reapplies an active query and updates dropdown summaries after localized labels refresh.</summary>
    /// <param name="sender">Localization binding that published the change</param>
    /// <param name="e">Notification that the settings labels should be refreshed</param>
    private void OnLocalizationChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (IsVisible)
            {
                RefreshSelectedComboBoxText();
                RefreshStorageReadout();
                ApplySettingsFilter(SettingsSearchBox.Text);
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Updates window feedback for shortcut capture and the save destination.</summary>
    /// <param name="sender">Settings view model that published the change</param>
    /// <param name="e">Property change checked for the destination or shortcut capture state</param>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.ScreenshotFolderLabel))
        {
            ScreenshotFolderError.IsVisible = false;
        }

        // After Esc via the global hook (or a successful capture), drop focus so the
        // "waiting for keys" state cannot linger on the hotkey box.
        if (e.PropertyName == nameof(SettingsViewModel.IsCapturingHotkey) &&
            !_vm.IsCapturingHotkey &&
            HotkeyBox.IsFocused)
        {
            ClearHotkeyFocus();
        }

        if (e.PropertyName == nameof(SettingsViewModel.IsCapturingScreenshotHotkey) &&
            !_vm.IsCapturingScreenshotHotkey &&
            ScreenshotHotkeyBox.IsFocused)
        {
            ClearHotkeyFocus();
        }
    }

    /// <summary>
    /// A ComboBox copies the selected item's text once, when the selection changes, so the closed
    /// box would keep the old language after a live switch. Re-selecting the same index makes it
    /// take a fresh copy (the index converter ignores the intermediate -1).
    /// </summary>
    private void RefreshSelectedComboBoxText()
    {
        foreach (var combo in this.GetVisualDescendants().OfType<ComboBox>())
        {
            var selected = combo.SelectedIndex;
            if (selected < 0)
            {
                continue;
            }
            combo.SelectedIndex = -1;
            combo.SelectedIndex = selected;
        }
    }

    /// <summary>Fits the settings window to the primary screen work area in device-independent units.</summary>
    /// <param name="e">Notification that the window has opened</param>
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (Screens.Primary is not { } screen)
        {
            return;
        }

        var maxH = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling - 48);
        var maxW = Math.Max(MinWidth, screen.WorkingArea.Width / screen.Scaling - 48);
        Height = Math.Min(Height, maxH);
        Width = Math.Min(Width, maxW);
        MaxHeight = maxH;
        MaxWidth = maxW;
    }

    /// <summary>Cancels active shortcut capture on Escape before the focused control handles it.</summary>
    /// <param name="sender">Settings window receiving the tunneled input event</param>
    /// <param name="e">Key event checked for Escape during shortcut capture</param>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!_vm.IsCapturingHotkey && !_vm.IsCapturingScreenshotHotkey)
        {
            HandleSettingsNavigation(e);
            return;
        }
        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_vm.IsCapturingHotkey)
        {
            _vm.CancelHotkeyCaptureCommand.Execute(null);
            ClearHotkeyFocus();
            e.Handled = true;
        }
        else if (_vm.IsCapturingScreenshotHotkey)
        {
            _vm.CancelScreenshotHotkeyCaptureCommand.Execute(null);
            ClearHotkeyFocus();
            e.Handled = true;
        }
    }

    /// <summary>Cancels shortcut capture when the pointer leaves the active shortcut field.</summary>
    /// <param name="sender">Settings window receiving the tunneled input event</param>
    /// <param name="e">Pointer press whose origin determines whether capture is cancelled</param>
    private void Window_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm.IsCapturingHotkey && e.Source is Visual hotkeySource && !IsWithin(HotkeyBox, hotkeySource))
        {
            _vm.CancelHotkeyCaptureCommand.Execute(null);
            ClearHotkeyFocus();
        }

        if (_vm.IsCapturingScreenshotHotkey && e.Source is Visual shotSource && !IsWithin(ScreenshotHotkeyBox, shotSource))
        {
            _vm.CancelScreenshotHotkeyCaptureCommand.Execute(null);
            ClearHotkeyFocus();
        }
    }

    /// <summary>Starts capturing a replacement panel shortcut when its field receives focus.</summary>
    /// <param name="sender">Panel shortcut field receiving focus</param>
    /// <param name="e">Focus notification for the panel shortcut field</param>
    private void HotkeyBox_GotFocus(object? sender, GotFocusEventArgs e) =>
        _vm.BeginHotkeyCaptureCommand.Execute(null);

    /// <summary>Ends panel shortcut capture when its field loses focus.</summary>
    /// <param name="sender">Panel shortcut field losing focus</param>
    /// <param name="e">Focus-loss notification for the panel shortcut field</param>
    private void HotkeyBox_LostFocus(object? sender, RoutedEventArgs e) =>
        _vm.CancelHotkeyCaptureCommand.Execute(null);

    /// <summary>Starts capturing a replacement screenshot shortcut when its field receives focus.</summary>
    /// <param name="sender">Screenshot shortcut field receiving focus</param>
    /// <param name="e">Focus notification for the screenshot shortcut field</param>
    private void ScreenshotHotkeyBox_GotFocus(object? sender, GotFocusEventArgs e) =>
        _vm.BeginScreenshotHotkeyCaptureCommand.Execute(null);

    /// <summary>Ends screenshot shortcut capture when its field loses focus.</summary>
    /// <param name="sender">Screenshot shortcut field losing focus</param>
    /// <param name="e">Focus-loss notification for the screenshot shortcut field</param>
    private void ScreenshotHotkeyBox_LostFocus(object? sender, RoutedEventArgs e) =>
        _vm.CancelScreenshotHotkeyCaptureCommand.Execute(null);

    /// <summary>Applies the selected app exclusions and dismisses the picker.</summary>
    /// <param name="sender">Control that commits the selected app exclusions</param>
    /// <param name="e">Routed click notification</param>
    private void ExcludePickDone_Click(object? sender, RoutedEventArgs e)
    {
        _vm.AddSelectedSourceAppsCommand.Execute(null);
        ExcludePickButton.Flyout?.Hide();
    }

    /// <summary>Stores an explicit local folder for direct saves while preserving the previous choice on cancellation or failure.</summary>
    /// <param name="sender">Button disabled while the native folder picker is open</param>
    /// <param name="e">Routed click notification</param>
    private async void ChooseScreenshotFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        ScreenshotFolderError.IsVisible = false;
        if (!StorageProvider.CanPickFolder)
        {
            ScreenshotFolderError.IsVisible = true;
            return;
        }

        button.IsEnabled = false;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = _vm.Loc["settings.capture.folder.choose"],
                AllowMultiple = false
            });
            using var folder = folders.FirstOrDefault();
            if (folder is null || !IsVisible)
            {
                return;
            }

            if (folder.TryGetLocalPath() is { Length: > 0 } path)
            {
                _vm.SetScreenshotFolder(path);
            }
            else
            {
                ScreenshotFolderError.IsVisible = true;
            }
        }
        catch (Exception)
        {
            ScreenshotFolderError.IsVisible = true;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    /// <summary>Clears shortcut input focus so the field exits capture mode.</summary>
    private void ClearHotkeyFocus()
    {
        // Prefer moving focus to the window chrome so LostFocus on the box also runs.
        Focus();
        TopLevel.GetTopLevel(this)?.FocusManager?.ClearFocus();
    }

    /// <summary>Show the exact counts from the pending request and dismiss when the settings owner closes.</summary>
    /// <param name="preview">Pending history-clear request with the counts to display</param>
    /// <returns>True only when the user confirms clearing history in an open settings window</returns>
    private Task<bool> ConfirmHistoryClearAsync(HistoryClearPreview preview) =>
        IsVisible && !_storageClosed
            ? new HistoryClearWindow(preview, _vm.Loc).ShowDialog<bool>(this)
            : Task.FromResult(false);

    /// <summary>Confirm other settings actions such as restoring defaults or a recovery copy.</summary>
    /// <param name="message">Message describing the pending settings action</param>
    /// <param name="confirmText">Localized label for the confirmation button</param>
    /// <returns>True if the user confirms, otherwise false</returns>
    private Task<bool> ShowConfirmDialogAsync(string message, string confirmText)
    {
        var tcs = new TaskCompletionSource<bool>();

        var confirm = new Button { Content = confirmText, Classes = { "danger" }, Padding = new Thickness(14, 6) };
        var cancel = new Button { Content = _vm.Loc["dialog.cancel"], IsCancel = true, Padding = new Thickness(14, 6) };
        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { cancel, confirm }
        };
        var dialog = new Window
        {
            Title = "ClipboardPal",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 18,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    buttons
                }
            }
        };

        confirm.Click += (_, _) => { tcs.TrySetResult(true); dialog.Close(); };
        cancel.Click += (_, _) => { tcs.TrySetResult(false); dialog.Close(); };
        dialog.Opened += (_, _) => cancel.Focus(NavigationMethod.Tab);
        dialog.Closed += (_, _) => tcs.TrySetResult(false);

        dialog.ShowDialog(this);
        return tcs.Task;
    }

    /// <summary>Opens the macOS Accessibility permission pane.</summary>
    /// <param name="sender">Control that opens the macOS Accessibility pane</param>
    /// <param name="e">Routed click notification</param>
    private void OpenAccessibilitySettings_Click(object? sender, RoutedEventArgs e) =>
        OpenMacPrivacyPane("Privacy_Accessibility");

    /// <summary>Opens the macOS Screen Recording permission pane.</summary>
    /// <param name="sender">Control that opens the macOS Screen Recording pane</param>
    /// <param name="e">Routed click notification</param>
    private void OpenScreenRecordingSettings_Click(object? sender, RoutedEventArgs e) =>
        OpenMacPrivacyPane("Privacy_ScreenCapture");

    /// <summary>
    /// The permission toggles below only record what the user has granted — this is the one
    /// button that actually does something, handing off to the real macOS settings pane.
    /// </summary>
    /// <param name="pane">Privacy pane identifier appended to the macOS settings URL</param>
    private static void OpenMacPrivacyPane(string pane)
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "open",
                Arguments = $"x-apple.systempreferences:com.apple.preference.security?{pane}",
                UseShellExecute = false
            });
        }
        catch
        {
            // Best effort — the toggle below still works without it.
        }
    }

    /// <summary>Checks whether an input event originated inside the specified visual.</summary>
    /// <param name="ancestor">Visual that should contain the event source</param>
    /// <param name="node">Event source to trace through its visual parents</param>
    /// <returns>True if the source is the specified visual or belongs to its visual subtree</returns>
    private static bool IsWithin(Visual ancestor, Visual? node)
    {
        for (var v = node; v is not null; v = v.GetVisualParent())
        {
            if (ReferenceEquals(v, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
