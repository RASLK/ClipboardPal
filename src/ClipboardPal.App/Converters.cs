using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

public sealed class RelativeTimeConverter : IValueConverter
{
    /// <summary>Set at startup so relative times follow the UI language.</summary>
    public static Func<string, string>? Localize { get; set; }

    /// <summary>Looks up a localized relative time label with an English default.</summary>
    private static string L(string key, string fallback) => Localize?.Invoke(key) ?? fallback;

    /// <summary>Formats an absolute timestamp using its distance from the local time.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not DateTime dt)
            return string.Empty;

        var delta = DateTime.Now - dt;
        // A picture has five actions in a 172-unit footer. Keep the full label in the tooltip.
        if (parameter is "compact")
        {
            if (delta.TotalMinutes < 1)
            {
                return L("time.now.short", "now");
            }
            if (delta.TotalHours < 1)
            {
                return string.Format(culture, L("time.min.short", "{0} min"), (int)delta.TotalMinutes);
            }
            return dt.ToString(dt.Date == DateTime.Today ? "HH:mm" : "dd.MM", culture);
        }
        if (delta.TotalMinutes < 1) return L("time.now", "just now");
        if (delta.TotalHours < 1) return string.Format(L("time.min", "{0} min ago"), (int)delta.TotalMinutes);
        if (dt.Date == DateTime.Today) return dt.ToString("HH:mm");
        if (dt.Date == DateTime.Today.AddDays(-1)) return string.Format(L("time.yesterday", "yesterday {0}"), dt.ToString("HH:mm"));
        return dt.ToString("dd.MM HH:mm");
    }

    /// <summary>Rejects writes from this display-only binding.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SlotVisibleConverter : IValueConverter
{
    /// <summary>Shows the badge only while the clip has an active slot.</summary>
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int n && n > 0;

    /// <summary>Rejects writes from this display-only binding.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class EnumMatchConverter : IValueConverter
{
    /// <summary>Checks whether the current enumeration value matches the option name.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter as string;

    /// <summary>Writes the selected option and ignores deselection when radio buttons share a setting.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string name && targetType.IsEnum)
            return Enum.Parse(targetType, name);
        return Avalonia.Data.BindingOperations.DoNothing;
    }
}

/// <summary>Binds NumericUpDown.Value (decimal?) ↔ an int property.</summary>
public sealed class IntToDecimalConverter : IValueConverter
{
    /// <summary>Adapts an integer setting to the decimal value required by a numeric input.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i ? (decimal)i : null;

    /// <summary>Writes a numeric input value once the input contains a valid number.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is decimal d ? (int)d : Avalonia.Data.BindingOperations.DoNothing;
}

/// <summary>Binds ComboBox.SelectedIndex ↔ enum property.</summary>
public sealed class EnumIntConverter : IValueConverter
{
    /// <summary>Maps an enumeration setting to the corresponding dropdown index.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Enum e ? System.Convert.ToInt32(e) : 0;

    /// <summary>Maps a dropdown selection to an enumeration value, ignoring the empty selection.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // A negative index means "nothing selected", not enum value -1.
        if (value is not int i || i < 0)
            return Avalonia.Data.BindingOperations.DoNothing;

        var type = ResolveEnumType(targetType, parameter);
        return type is not null && type.IsEnum
            ? Enum.ToObject(type, i)
            : Avalonia.Data.BindingOperations.DoNothing;
    }

    /// <summary>
    /// An explicit table rather than Type.GetType(string): the reflective lookup is invisible to
    /// the trimmer, which then either keeps every type or silently drops the ones only named in
    /// XAML. List each enum whose binding passes its name as a converter parameter.
    /// </summary>
    private static Type? ResolveEnumType(Type targetType, object? parameter)
    {
        if (targetType.IsEnum) return targetType;
        if (parameter is Type t) return t;

        return (parameter as string) switch
        {
            nameof(ClipAction) => typeof(ClipAction),
            nameof(UiLanguage) => typeof(UiLanguage),
            nameof(CopySoundKind) => typeof(CopySoundKind),
            nameof(HistoryRetention) => typeof(HistoryRetention),
            nameof(ScreenshotFormat) => typeof(ScreenshotFormat),
            _ => null
        };
    }
}

/// <summary>Ready/not-ready glyph for the OCR engine list: a check or an exclamation mark.</summary>
public sealed class OcrReadyIconConverter : IValueConverter
{
    private static readonly Geometry Ready = Geometry.Parse(
        "M21,7L9,19L3.5,13.5L4.91,12.09L9,16.17L19.59,5.59L21,7Z");

    private static readonly Geometry Problem = Geometry.Parse(
        "M13,14H11V9H13M13,18H11V16H13M1,21H23L12,2L1,21Z");

    /// <summary>Chooses the ready or warning glyph for a recognition engine.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Ready : Problem;

    /// <summary>Rejects writes from this display-only binding.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Colours that list: green for a working engine, the theme's error red otherwise.</summary>
public sealed class OcrReadyBrushConverter : IValueConverter
{
    private static readonly IBrush Ready = new SolidColorBrush(Color.Parse("#FF32C766"));

    /// <summary>Chooses the ready brush or the active palette's error brush for a recognition engine.</summary>
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true)
            return Ready;

        // Resources.TryGetResource rather than a hardcoded red: the error colour differs between
        // the light and dark dictionaries.
        if (Application.Current?.Resources.TryGetResource(
                "ErrorBrush", Application.Current.ActualThemeVariant, out var found) == true &&
            found is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.Parse("#FFFF5A5A"));
    }

    /// <summary>Rejects writes from this display-only binding.</summary>
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
