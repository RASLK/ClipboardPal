namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Adds the card spacing and panel motion controls in all supported languages.</summary>
    private static void AddAppearanceTranslations()
    {
        Translate(
            key: "appearance.density",
            english: "Card density",
            russian: "Плотность карточек",
            german: "Kartendichte",
            french: "Densité des cartes",
            chinese: "卡片密度",
            japanese: "カードの間隔");
        Translate(
            key: "appearance.density.compact",
            english: "Compact",
            russian: "Компактная",
            german: "Kompakt",
            french: "Compacte",
            chinese: "紧凑",
            japanese: "コンパクト");
        Translate(
            key: "appearance.density.comfortable",
            english: "Comfortable",
            russian: "Обычная",
            german: "Normal",
            french: "Confortable",
            chinese: "适中",
            japanese: "標準");
        Translate(
            key: "appearance.density.spacious",
            english: "Spacious",
            russian: "Свободная",
            german: "Geräumig",
            french: "Aérée",
            chinese: "宽松",
            japanese: "ゆったり");
        Translate(
            key: "appearance.density.hint",
            english: "Adjust spacing and the amount of text shown in the current panel view.",
            russian: "Настроить отступы и объём видимого текста в текущем виде панели.",
            german: "Abstände und Länge der Textausschnitte in der aktuellen Panelansicht einstellen.",
            french: "Régler les espacements et la longueur du texte visible dans la vue actuelle.",
            chinese: "调整当前面板视图中的间距和可见文本量。",
            japanese: "現在のパネル表示で間隔と表示するテキスト量を調整します。");
        Translate(
            key: "appearance.effects",
            english: "Panel effects",
            russian: "Эффекты панели",
            german: "Paneleffekte",
            french: "Effets du panneau",
            chinese: "面板动效",
            japanese: "パネルの演出");
        Translate(
            key: "appearance.effects.off",
            english: "Off",
            russian: "Выключены",
            german: "Aus",
            french: "Désactivés",
            chinese: "关闭",
            japanese: "オフ");
        Translate(
            key: "appearance.effects.subtle",
            english: "Subtle",
            russian: "Сдержанные",
            german: "Dezent",
            french: "Discrets",
            chinese: "轻微",
            japanese: "控えめ");
        Translate(
            key: "appearance.effects.standard",
            english: "Standard",
            russian: "Обычные",
            german: "Standard",
            french: "Standard",
            chinese: "标准",
            japanese: "標準");
        Translate(
            key: "appearance.effects.hint",
            english: "Set the strength of selection, queue and preview effects. Reduce motion overrides this choice.",
            russian: "Настроить эффекты выбора, очереди и предпросмотра. Сокращение движения имеет приоритет.",
            german: "Effekte für Auswahl, Warteschlange und Vorschau einstellen. „Bewegung reduzieren“ hat Vorrang.",
            french: "Régler les effets de sélection, de file et d’aperçu. La réduction des animations est prioritaire.",
            chinese: "设置选择、队列和预览的动效强度。“减少动画”优先。",
            japanese: "選択、キュー、プレビューの演出の強さを設定します。動きを減らす設定が優先されます。");
    }
}
