namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers private region editing controls and validation messages in every supported language.</summary>
    private static void AddOcrRegionEditingTranslations()
    {
        Translate("shot.ocr.zones.editText", "Edit text", "Исправить текст", "Text bearbeiten", "Modifier le texte",
            "编辑文字", "テキストを編集");
        Translate("shot.ocr.zones.editRegionText", "Edit text in region {0}", "Текст области {0}", "Text in Bereich {0} bearbeiten",
            "Modifier le texte de la zone {0}", "编辑区域 {0} 的文字", "範囲 {0} のテキストを編集");
        Translate("shot.ocr.zones.applyText", "Apply", "Применить", "Übernehmen", "Appliquer", "应用", "適用");
        Translate("shot.ocr.zones.editTextHint",
            "Enter starts a new line. {0} applies the edit.",
            "Enter добавляет новую строку. {0} применяет правку.",
            "Eingabe beginnt eine neue Zeile. {0} übernimmt die Änderung.",
            "Entrée ajoute une nouvelle ligne. {0} applique la modification.",
            "Enter 换行，{0} 应用修改。",
            "Enter で改行、{0} で変更を適用します。");
        Translate("shot.ocr.zones.editTextEmpty", "Enter some text for this region.", "Введите текст для этой области.",
            "Geben Sie Text für diesen Bereich ein.", "Saisissez du texte pour cette zone.", "请输入此区域的文字。",
            "この範囲のテキストを入力してください。");
        Translate("shot.ocr.zones.editTextTooLong", "Shorten this text to fit the combined result.",
            "Сократите этот текст, чтобы он поместился в общий результат.",
            "Kürzen Sie diesen Text, damit das Gesamtergebnis in die Längengrenze passt.",
            "Raccourcissez ce texte pour respecter la limite du résultat assemblé.", "请缩短此文字，使合并结果符合长度限制。",
            "結合結果が長さの上限を超えないよう、このテキストを短くしてください。");
    }
}
