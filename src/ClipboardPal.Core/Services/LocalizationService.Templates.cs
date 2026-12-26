namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers template editing, preview, storage and confirmation text in all supported languages.</summary>
    static partial void AddTemplateTranslations()
    {
        Translate("templates.title", "Text templates", "Текстовые шаблоны", "Textvorlagen", "Modèles de texte", "文本模板", "テキストテンプレート");
        Translate("templates.library", "Saved templates", "Сохранённые шаблоны", "Gespeicherte Vorlagen", "Modèles enregistrés", "已保存的模板", "保存済みのテンプレート");
        Translate("templates.unsaved", "Unsaved draft", "Несохранённый черновик", "Ungespeicherter Entwurf", "Brouillon non enregistré", "未保存的草稿", "未保存の下書き");
        Translate("templates.new", "New", "Создать", "Neu", "Nouveau", "新建", "新規");
        Translate("templates.save", "Save template", "Сохранить шаблон", "Vorlage speichern", "Enregistrer le modèle", "保存模板", "テンプレートを保存");
        Translate("templates.delete", "Delete", "Удалить", "Löschen", "Supprimer", "删除", "削除");
        Translate("templates.name", "Template name", "Название шаблона", "Vorlagenname", "Nom du modèle", "模板名称", "テンプレート名");
        Translate("templates.body", "Template text", "Текст шаблона", "Vorlagentext", "Texte du modèle", "模板文本", "テンプレートの本文");
        Translate("templates.preview", "Preview", "Предпросмотр", "Vorschau", "Aperçu", "预览", "プレビュー");
        Translate("templates.copy", "Copy result", "Копировать результат", "Ergebnis kopieren", "Copier le résultat", "复制结果", "結果をコピー");
        Translate("templates.syntax",
            "Use {{name}} to add an input field, {{date}} and {{time}} for local date and time, and {{clip}} for the selected card’s text. Type {{{{ for literal {{.",
            "{{имя}} добавляет поле ввода, {{date}} и {{time}} — местную дату и время, {{clip}} — текст выбранной карточки. Чтобы вывести {{, введите {{{{.",
            "{{name}} fügt ein Eingabefeld hinzu, {{date}} und {{time}} das lokale Datum und die Uhrzeit, {{clip}} den Text der ausgewählten Karte. Für wörtliches {{ geben Sie {{{{ ein.",
            "Utilisez {{nom}} pour un champ de saisie, {{date}} et {{time}} pour la date et l’heure locales, et {{clip}} pour le texte de la carte sélectionnée. Saisissez {{{{ pour afficher {{.",
            "用 {{姓名}} 添加输入字段，{{date}} 和 {{time}} 插入本地日期和时间，{{clip}} 插入所选卡片的文本。输入 {{{{ 可显示 {{。",
            "{{名前}} で入力欄、{{date}} と {{time}} で現在地の日付と時刻、{{clip}} で選択したカードのテキストを挿入できます。{{ を表示するには {{{{ と入力します。");
        Translate("templates.example.name", "Example greeting", "Пример приветствия", "Beispiel für eine Begrüßung", "Exemple de salutation", "问候语示例", "あいさつの例");
        Translate("templates.example.body", "Hello, {{name}}!\nDate: {{date}}", "Привет, {{имя}}!\nДата: {{date}}", "Hallo, {{name}}!\nDatum: {{date}}", "Bonjour {{nom}} !\nDate : {{date}}", "你好，{{姓名}}！\n日期：{{date}}", "{{名前}}さん、こんにちは！\n日付：{{date}}");
        Translate("templates.empty", "Enter template text to see the result.", "Введите текст шаблона, чтобы увидеть результат.", "Geben Sie einen Vorlagentext für die Vorschau ein.", "Saisissez un modèle pour voir le résultat.", "输入模板文本以查看结果。", "テンプレートの本文を入力すると結果が表示されます。");
        Translate("templates.invalid", "Close each field with }}. Use letters, digits, underscores or hyphens in field names.", "Закрывайте каждое поле символами }}. В именах полей используйте буквы, цифры, подчёркивания или дефисы.", "Schließen Sie jedes Feld mit }}. Feldnamen dürfen Buchstaben, Ziffern, Unterstriche und Bindestriche enthalten.", "Fermez chaque champ par }}. Les noms de champs acceptent les lettres, les chiffres, les traits de soulignement et les tirets.", "用 }} 闭合每个字段。字段名可使用字母、数字、下划线和连字符。", "各フィールドを }} で閉じてください。名前には文字、数字、アンダースコア、ハイフンを使えます。");
        Translate("templates.tooLarge", "The template or its result is too long.", "Текст шаблона или результат слишком длинный.", "Die Vorlage oder das Ergebnis ist zu lang.", "Le modèle ou le résultat est trop long.", "模板或结果过长。", "テンプレートまたは結果が長すぎます。");
        Translate("templates.tooManyFields", "Use up to 24 different input fields.", "Используйте до 24 разных полей ввода.", "Verwenden Sie höchstens 24 verschiedene Eingabefelder.", "Utilisez au maximum 24 champs de saisie différents.", "最多可使用 24 个不同的输入字段。", "入力欄は24種類まで使えます。");
        Translate("templates.missingValue", "Fill the remaining fields before copying.", "Заполните оставшиеся поля перед копированием.", "Füllen Sie vor dem Kopieren die übrigen Felder aus.", "Renseignez les champs restants avant de copier.", "复制前请填写剩余字段。", "コピーする前に残りの欄を入力してください。");
        Translate("templates.missingClip", "Select a card with text in the panel, then reopen templates to use {{clip}}.", "Выберите карточку с текстом на панели и снова откройте шаблоны, чтобы использовать {{clip}}.", "Wählen Sie in der Zwischenablage eine Karte mit Text und öffnen Sie die Vorlagen erneut, um {{clip}} zu verwenden.", "Pour utiliser {{clip}}, sélectionnez une carte contenant du texte dans le panneau, puis rouvrez les modèles.", "要使用 {{clip}}，请在面板中选择含文本的卡片，然后重新打开模板。", "{{clip}} を使うには、パネルでテキストのあるカードを選び、テンプレートを開き直してください。");
        Translate("templates.ready", "Ready to copy.", "Можно копировать.", "Bereit zum Kopieren.", "Prêt à copier.", "可以复制。", "コピーできます。");
        Translate("templates.delete.confirm", "Delete the saved template “{0}”?", "Удалить сохранённый шаблон «{0}»?", "Die gespeicherte Vorlage „{0}“ löschen?", "Supprimer le modèle enregistré « {0} » ?", "删除已保存的模板“{0}”？", "保存済みのテンプレート「{0}」を削除しますか？");
        Translate("templates.library.error", "The template file could not be read or changed. The draft is still available.", "Не удалось прочитать или изменить файл шаблонов. Черновик доступен.", "Die Vorlagendatei konnte nicht gelesen oder geändert werden. Der Entwurf ist weiterhin verfügbar.", "Impossible de lire ou de modifier le fichier des modèles. Le brouillon reste disponible.", "无法读取或更改模板文件。仍可使用草稿。", "テンプレートファイルを読み込めないか、変更できませんでした。下書きは引き続き使えます。");
        Translate("templates.library.duplicate", "A template with this name already exists.", "Шаблон с таким названием уже есть.", "Eine Vorlage mit diesem Namen ist bereits vorhanden.", "Un modèle porte déjà ce nom.", "已存在同名模板。", "この名前のテンプレートは既にあります。");
        Translate("templates.library.conflict", "The saved templates changed. Reopen this window before saving or deleting.", "Сохранённые шаблоны изменились. Откройте окно заново перед сохранением или удалением.", "Die gespeicherten Vorlagen wurden geändert. Öffnen Sie das Fenster vor dem Speichern oder Löschen erneut.", "Les modèles enregistrés ont changé. Rouvrez cette fenêtre avant d’enregistrer ou de supprimer un modèle.", "已保存的模板有变化。请重新打开此窗口再保存或删除。", "保存済みのテンプレートが変更されました。保存や削除の前にウィンドウを開き直してください。");
        Translate("templates.library.full", "The template library is full.", "Хранилище шаблонов заполнено.", "Die Vorlagensammlung ist voll.", "La bibliothèque de modèles est pleine.", "模板库已满。", "テンプレートの保存容量が上限に達しました。");
        Translate("templates.library.loading", "Loading templates…", "Загружаем шаблоны…", "Vorlagen werden geladen…", "Chargement des modèles…", "正在加载模板…", "テンプレートを読み込んでいます…");
        Translate("templates.library.updating", "Updating saved templates…", "Обновляем сохранённые шаблоны…", "Gespeicherte Vorlagen werden aktualisiert…", "Mise à jour des modèles enregistrés…", "正在更新已保存的模板…", "保存済みのテンプレートを更新しています…");
        Translate("templates.library.saved", "Template saved.", "Шаблон сохранён.", "Vorlage gespeichert.", "Modèle enregistré.", "模板已保存。", "テンプレートを保存しました。");
        Translate("templates.library.deleted", "Template deleted.", "Шаблон удалён.", "Vorlage gelöscht.", "Modèle supprimé.", "模板已删除。", "テンプレートを削除しました。");
    }
}
