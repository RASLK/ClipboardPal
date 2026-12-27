using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace ClipboardPal;

internal partial class SettingsWindow
{
    /// <summary>Routes search and gallery shortcuts while leaving text composition and other settings controls alone.</summary>
    private void HandleSettingsNavigation(KeyEventArgs e)
    {
        var focus = FocusManager?.GetFocusedElement();
        var searchFocused = ReferenceEquals(focus, SettingsSearchBox);
        var tabFocused = focus is TabItem tab && SettingsTabs.Items.Contains(tab);
        var findModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (searchFocused && SettingsSearchBox.GetVisualDescendants().OfType<TextPresenter>()
            .Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText)))
        {
            return;
        }
        if (e.Key == Key.F && e.KeyModifiers == findModifier)
        {
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        var radio = focus as RadioButton;
        var galleryFocused = radio is not null && ThemeChoices.Children.Contains(radio);
        var resultsFocused = _isFiltering && (galleryFocused ||
            focus is ScrollViewer page && ReferenceEquals(page, (SettingsTabs.SelectedItem as TabItem)?.Content));
        if (e.Key == Key.Escape && (searchFocused || tabFocused || resultsFocused || SearchEmptyState.IsKeyboardFocusWithin)
            && !string.IsNullOrEmpty(SettingsSearchBox.Text))
        {
            ClearSettingsQuery();
            e.Handled = true;
        }
        else if (searchFocused && _isFiltering && e.Key == Key.Enter)
        {
            FocusSearchResults();
            e.Handled = true;
        }
        else if ((tabFocused || (searchFocused && _isFiltering)) && e.Key is Key.Up or Key.Down)
        {
            e.Handled = MoveSettingsSection(e.Key == Key.Down ? 1 : -1, tabFocused);
        }
        else if (galleryFocused && radio is not null)
        {
            e.Handled = MoveThemeSelection(radio, e.Key);
        }
    }

    /// <summary>Selects the next visible section and scrolls the rail to reveal its marker.</summary>
    private bool MoveSettingsSection(int direction, bool focusSection)
    {
        var categories = SettingsTabs.Items.OfType<TabItem>().Where(tab => tab.IsVisible).ToArray();
        if (categories.Length == 0)
        {
            return false;
        }

        var index = Array.IndexOf(categories, SettingsTabs.SelectedItem);
        var next = categories[(index + direction + categories.Length) % categories.Length];
        SettingsTabs.SelectedItem = next;
        next.BringIntoView();
        if (focusSection)
        {
            next.Focus(NavigationMethod.Directional);
        }
        return true;
    }

    /// <summary>Enters the result page without triggering an action or putting a shortcut field in capture mode.</summary>
    private void FocusSearchResults()
    {
        if (SettingsTabs.SelectedItem is not TabItem { Content: ScrollViewer page })
        {
            return;
        }

        var visibleOptions = ThemeChoices.Children.OfType<RadioButton>()
            .Where(option => option.IsEffectivelyVisible).ToArray();
        var option = visibleOptions.FirstOrDefault(item => item.IsChecked == true) ?? visibleOptions.FirstOrDefault();
        if (ReferenceEquals(SettingsTabs.SelectedItem, AppearanceTab) && option is not null)
        {
            option.Focus(NavigationMethod.Directional);
            option.BringIntoView();
            return;
        }

        page.Focusable = true;
        page.IsTabStop = false;
        page.Focus(NavigationMethod.Directional);
    }

    /// <summary>Moves across the visible gallery using the current layout's columns.</summary>
    private bool MoveThemeSelection(RadioButton radio, Key key)
    {
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
        {
            return false;
        }

        var options = ThemeChoices.Children.OfType<RadioButton>().Where(option => option.IsVisible).ToArray();
        var index = Array.IndexOf(options, radio);
        var next = key switch
        {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Up => index - ThemeChoices.Columns,
            Key.Down => index + ThemeChoices.Columns,
            Key.Home => 0,
            _ => options.Length - 1
        };
        if (next >= 0 && next < options.Length)
        {
            var option = options[next];
            option.Focus(NavigationMethod.Directional);
            option.SetCurrentValue(RadioButton.IsCheckedProperty, true);
            option.BringIntoView();
        }
        return true;
    }
}
