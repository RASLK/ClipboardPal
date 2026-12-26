namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the optional screenshot OCR review and its failure feedback in all supported languages.</summary>
    static partial void AddOcrReviewTranslations()
    {
        Translate("shot.ocr.review.copying", "Copying…", "Копирование…", "Kopieren…", "Copie…", "正在复制…", "コピー中…");
        Translate("shot.copy.unconfirmed", "Copy unconfirmed. Check the clipboard.", "Копирование не подтверждено. Проверьте буфер.",
            "Kopieren unbestätigt. Zwischenablage prüfen.", "Copie non confirmée. Vérifiez le presse-papiers.",
            "复制未确认。请检查剪贴板。", "コピー未確認。クリップボードを確認してください。");
        Translate("shot.ocr.review.unconfirmed",
            "The system has not confirmed the copy. It may still finish after you close this window. Check the clipboard before trying again.",
            "Система не подтвердила копирование. Оно может завершиться после закрытия окна. Перед повтором проверьте буфер обмена.",
            "Das System hat das Kopieren nicht bestätigt. Es kann nach dem Schließen noch abgeschlossen werden. Prüfen Sie vor einem erneuten Versuch die Zwischenablage.",
            "Le système n’a pas confirmé la copie. Elle peut encore se terminer après la fermeture. Vérifiez le presse-papiers avant de réessayer.",
            "系统尚未确认复制。关闭窗口后仍可能完成复制。请先检查剪贴板，再决定是否重试。",
            "システムからコピーの確認がありません。画面を閉じた後に完了する場合があります。再試行の前にクリップボードを確認してください。");
        Translate("shot.ocr.review", "Review text", "Проверить текст", "Text prüfen", "Vérifier le texte", "校对文字", "テキストを確認");
        Translate("shot.ocr.review.region", "Selected area", "Выбранная область", "Ausgewählter Bereich", "Zone sélectionnée", "所选区域", "選択範囲");
        Translate("shot.ocr.review.original", "Recognized text", "Распознанный текст", "Erkannter Text", "Texte reconnu", "原始识别结果", "認識したテキスト");
        Translate("shot.ocr.review.edit", "Text to copy", "Текст для копирования", "Zu kopierender Text", "Texte à copier", "要复制的文字", "コピーするテキスト");
        Translate("shot.ocr.review.unavailable", "No text recognition engine is available", "Нет доступного движка распознавания текста",
            "Keine Texterkennung verfügbar", "Aucun moteur de reconnaissance de texte disponible", "没有可用的文字识别引擎", "利用できる文字認識エンジンがありません");
        Translate("shot.ocr.review.failed", "Text recognition failed", "Не удалось распознать текст",
            "Texterkennung fehlgeschlagen", "Échec de la reconnaissance de texte", "文字识别失败", "文字を認識できませんでした");
        Translate("shot.ocr.review.empty", "No text found in the selected area", "В выделенной области текст не найден",
            "Kein Text im ausgewählten Bereich gefunden", "Aucun texte trouvé dans la zone sélectionnée", "所选区域未找到文字", "選択範囲にテキストが見つかりませんでした");
        Translate("shot.ocr.review.format", "Local formatting", "Форматирование текста", "Lokale Formatierung", "Mise en forme locale", "本地格式化", "ローカル整形");
        Translate("shot.ocr.review.preview", "Preview", "Предпросмотр", "Vorschau", "Aperçu", "预览", "プレビュー");
        Translate("shot.ocr.review.back", "Back", "Назад", "Zurück", "Retour", "返回", "戻る");
        Translate("shot.ocr.review.apply", "Use result", "Применить", "Übernehmen", "Appliquer", "应用结果", "結果を適用");
        Translate("shot.ocr.review.unchanged", "This format made no changes.", "Форматирование ничего не изменило.",
            "Die Formatierung hat nichts geändert.", "La mise en forme n’a rien changé.", "此格式未更改内容。", "整形による変更はありません。");
        Translate("shot.ocr.review.mode.Text", "Text", "Текст", "Text", "Texte", "文本", "テキスト");
        Translate("shot.ocr.review.mode.Code", "Code", "Код", "Code", "Code", "代码", "コード");
        Translate("shot.ocr.review.mode.Columns", "Columns", "Столбцы", "Spalten", "Colonnes", "列", "列");
        Translate("shot.ocr.review.mode.Numbers", "Numbers", "Числа", "Zahlen", "Nombres", "数字", "数値");
        Translate("shot.ocr.review.mode.Text.hint", "Removes spaces and tabs at the ends of lines.",
            "Убирает пробелы и табуляцию в конце строк.", "Entfernt Leerzeichen und Tabulatoren am Zeilenende.",
            "Supprime les espaces et les tabulations en fin de ligne.", "删除行末的空格和制表符。", "行末の空白とタブを取り除きます。");
        Translate("shot.ocr.review.mode.Code.hint", "Shows the draft in a fixed-width font and keeps every character as written.",
            "Показывает черновик моноширинным шрифтом и сохраняет все символы.",
            "Zeigt den Entwurf in Festbreitenschrift und lässt alle Zeichen unverändert.",
            "Affiche le brouillon en police à chasse fixe et conserve chaque caractère.",
            "以等宽字体显示草稿，保留所有字符。", "下書きを等幅で表示し、文字はそのまま残します。");
        Translate("shot.ocr.review.mode.Columns.hint", "Turns repeated spaces into tabs when at least two rows have the same number of gaps.",
            "Заменяет группы пробелов табуляцией, если в двух или более строках одинаковое число таких разрывов.",
            "Ersetzt Gruppen von Leerzeichen durch Tabulatoren, wenn mindestens zwei Zeilen gleich viele solche Abstände haben.",
            "Remplace les suites d’espaces par des tabulations si au moins deux lignes ont le même nombre de séparations.",
            "至少两行有相同数量的空格分隔时，将连续空格替换为制表符。",
            "2 行以上で連続した空白の区切り数が同じ場合に、その空白をタブに置き換えます。");
        Translate("shot.ocr.review.mode.Numbers.hint", "Trims spaces around standalone integers or decimals and keeps the digits, signs and separators.",
            "Убирает пробелы вокруг отдельных целых или дробных чисел. Цифры, знаки и разделители сохраняются.",
            "Entfernt Leerraum um einzelne Ganz- oder Dezimalzahlen. Ziffern, Vorzeichen und Trennzeichen bleiben erhalten.",
            "Retire les espaces autour des entiers ou décimaux isolés en conservant les chiffres, les signes et les séparateurs.",
            "去掉独立整数或小数两侧的空格，保留数字、正负号和分隔符。",
            "単独の整数や小数の前後の空白を取り除きます。数字、符号、区切り文字はそのまま残します。");
    }
}
