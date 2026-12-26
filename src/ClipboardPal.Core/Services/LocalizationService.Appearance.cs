namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Adds the card spacing and panel motion controls in all supported languages.</summary>
    private static void AddAppearanceTranslations()
    {
        Translate("appearance.density", "Card density", "Плотность карточек", "Kartendichte",
            "Densité des cartes", "卡片密度", "カードの間隔");
        Translate("appearance.density.compact", "Compact", "Компактная", "Kompakt", "Compacte", "紧凑", "コンパクト");
        Translate("appearance.density.comfortable", "Comfortable", "Обычная", "Normal", "Confortable", "适中", "標準");
        Translate("appearance.density.spacious", "Spacious", "Свободная", "Geräumig", "Aérée", "宽松", "ゆったり");
        Translate("appearance.density.hint",
            "Adjust spacing and the amount of text shown in the current panel view.",
            "Настроить отступы и объём видимого текста в текущем виде панели.",
            "Abstände und Länge der Textausschnitte in der aktuellen Panelansicht einstellen.",
            "Régler les espacements et la longueur du texte visible dans la vue actuelle.",
            "调整当前面板视图中的间距和可见文本量。",
            "現在のパネル表示で間隔と表示するテキスト量を調整します。");
        Translate("appearance.effects", "Panel effects", "Эффекты панели", "Paneleffekte", "Effets du panneau",
            "面板动效", "パネルの演出");
        Translate("appearance.effects.off", "Off", "Выключены", "Aus", "Désactivés", "关闭", "オフ");
        Translate("appearance.effects.subtle", "Subtle", "Сдержанные", "Dezent", "Discrets", "轻微", "控えめ");
        Translate("appearance.effects.standard", "Standard", "Обычные", "Standard", "Standard", "标准", "標準");
        Translate("appearance.effects.hint",
            "Set the strength of selection, queue and preview effects. Reduce motion overrides this choice.",
            "Настроить эффекты выбора, очереди и предпросмотра. Сокращение движения имеет приоритет.",
            "Effekte für Auswahl, Warteschlange und Vorschau einstellen. „Bewegung reduzieren“ hat Vorrang.",
            "Régler les effets de sélection, de file et d’aperçu. La réduction des animations est prioritaire.",
            "设置选择、队列和预览的动效强度。“减少动画”优先。",
            "選択、キュー、プレビューの演出の強さを設定します。動きを減らす設定が優先されます。");
    }
}
