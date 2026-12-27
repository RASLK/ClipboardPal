namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Adds card preview labels and the selection gesture hint.</summary>
    private static void AddCardKindTranslations()
    {
        Translate("type.code", "Code", "Код", "Code", "Code", "代码", "コード");
        Translate("type.color", "Color", "Цвет", "Farbe", "Couleur", "颜色", "色");
        Translate("tip.card.select",
            "Select card without pasting",
            "Выбрать карточку без вставки",
            "Karte ohne Einfügen auswählen",
            "Sélectionner la carte sans coller",
            "选择卡片而不粘贴",
            "貼り付けずにカードを選択");
    }
}
