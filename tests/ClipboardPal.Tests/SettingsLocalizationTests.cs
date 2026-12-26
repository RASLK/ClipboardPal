using System.Globalization;
using System.Text;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class SettingsLocalizationTests
{
    /// <summary>Checks that each settings message accepts its runtime argument and displays it exactly once.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public void SettingsTemplatesKeepTheRequiredPlaceholder(UiLanguage language)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(language);

        (string Key, object Argument, string Expected)[] samples =
        [
            ("hint.quickslots", "keyboard-fixture", "keyboard-fixture"),
            ("settings.capture.duration.value", 17, "17"),
            ("settings.excluded.count", 23, "23"),
            ("upd.uptodate", "80.71.29", "80.71.29"),
            ("upd.available", "40.61.83", "40.61.83"),
            ("upd.downloading", 62, "62"),
        ];

        foreach (var (key, argument, expected) in samples)
        {
            var format = CompositeFormat.Parse(localization[key]);
            Assert.True(format.MinimumArgumentCount == 1, $"{language}/{key}: expected one format argument.");
            var rendered = string.Format(CultureInfo.InvariantCulture, format, argument);
            Assert.True(rendered.Split(expected, StringSplitOptions.None).Length == 2,
                $"{language}/{key}: expected the supplied argument exactly once.");
        }
    }
}
