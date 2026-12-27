namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Adds the gallery heading and settings search navigation guidance.</summary>
    private static void AddGalleryTranslations()
    {
        Translate("theme.gallery", "Themes", "Темы", "Designs", "Thèmes", "主题", "テーマ");
        Translate("settings.search.navigation",
            "Use ↑ and ↓ to choose a section, then press Enter.",
            "Выберите раздел клавишами ↑ и ↓, затем нажмите Enter.",
            "Abschnitt mit ↑ und ↓ wählen, dann Eingabetaste drücken.",
            "Choisissez une rubrique avec ↑ et ↓, puis appuyez sur Entrée.",
            "用 ↑ 和 ↓ 选择类别，然后按 Enter。",
            "↑ と ↓ で項目を選び、Enter キーを押します。");
    }
}
