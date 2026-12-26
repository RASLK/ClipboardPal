namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the field paste commands, step guidance and delivery outcomes.</summary>
    private static void AddFieldPasteTranslations()
    {
        Translate("field.start", "Paste field by field…", "Вставить по полям…",
            "Feld für Feld einfügen…", "Coller champ par champ…", "逐字段粘贴…", "項目ごとにペースト…");
        Translate("field.title", "Field-by-field paste", "Вставка по полям",
            "Feld für Feld einfügen", "Collage champ par champ", "逐字段粘贴", "項目ごとのペースト");
        Translate("field.progress", "Field {0} of {1}", "Поле {0} из {1}",
            "Feld {0} von {1}", "Champ {0} sur {1}", "字段 {0} / {1}", "項目 {0} / {1}");
        Translate("field.confirm", "Paste", "Вставить", "Einfügen", "Coller", "粘贴", "ペースト");
        Translate("field.return", "Back to queue", "К очереди",
            "Zurück zur Warteschlange", "Retour à la file", "返回队列", "キューに戻る");
        Translate("field.next", "After pasting, move to the next field and reopen the panel.",
            "После вставки перейдите в следующее поле и снова откройте панель.",
            "Danach das nächste Feld wählen und das Panel erneut öffnen.",
            "Après le collage, passez au champ suivant et rouvrez le panneau.",
            "粘贴后，请移至下一个字段并重新打开面板。", "ペースト後、次の項目に移動してパネルを開き直してください。");
        Translate("field.sending", "Sending paste command…", "Отправляем команду вставки…",
            "Einfügebefehl wird gesendet…", "Envoi de la commande de collage…", "正在发送粘贴命令…", "ペースト操作を送信中…");
        Translate("field.unavailable", "Cannot verify the target window or input. Use regular copy.",
            "Не удалось проверить окно назначения или ввод. Воспользуйтесь обычным копированием.",
            "Zielfenster oder Eingabe nicht prüfbar. Verwenden Sie die normale Kopierfunktion.",
            "Impossible de vérifier la fenêtre cible ou la saisie. Utilisez la copie habituelle.",
            "无法验证目标窗口或输入。请使用普通复制。", "ペースト先のウィンドウまたは入力を確認できません。通常のコピーを使ってください。");
        Translate("field.changed", "The target window changed. Field-by-field paste stopped.",
            "Окно назначения изменилось. Вставка по полям остановлена.",
            "Das Zielfenster hat sich geändert. Das feldweise Einfügen wurde beendet.",
            "La fenêtre cible a changé. Le collage champ par champ a été interrompu.",
            "目标窗口已更改，逐字段粘贴已停止。", "貼り付け先のウィンドウが変わったため、項目ごとのペーストを中止しました。");
        Translate("field.expired", "Field-by-field paste timed out.", "Время вставки по полям истекло.",
            "Die Zeit für das feldweise Einfügen ist abgelaufen.",
            "Le délai du collage champ par champ a expiré.", "逐字段粘贴已超时。", "項目ごとのペーストは時間切れになりました。");
        Translate("field.queueChanged", "The queue changed. Check its order.",
            "Очередь изменилась. Проверьте порядок карточек.",
            "Die Warteschlange hat sich geändert. Prüfen Sie die Reihenfolge.",
            "La file a changé. Vérifiez l’ordre des cartes.", "队列已更改。请检查卡片顺序。", "キューが変わりました。カードの順序を確認してください。");
        Translate("field.manual", "Automatic paste is unavailable. The text was copied. Paste it manually.",
            "Автовставка недоступна. Текст скопирован, вставьте его вручную.",
            "Automatisches Einfügen ist nicht verfügbar. Der Text wurde kopiert. Fügen Sie ihn manuell ein.",
            "Le collage automatique est indisponible. Le texte a été copié. Collez-le manuellement.",
            "无法自动粘贴。文本已复制，请手动粘贴。", "自動ペーストを利用できません。テキストをコピーしました。手動でペーストしてください。");
        Translate("field.failed", "Paste could not be confirmed. Check the field first.",
            "Не удалось подтвердить вставку. Сначала проверьте поле.",
            "Das Einfügen konnte nicht bestätigt werden. Prüfen Sie zuerst das Feld.",
            "Impossible de confirmer le collage. Vérifiez d’abord le champ.",
            "无法确认是否已粘贴。请先检查字段。", "ペーストを確認できませんでした。まず入力欄を確認してください。");
        Translate("field.savedFailed", "The paste command was sent. The queue update could not be confirmed. Check the field and the queue.",
            "Команда вставки отправлена. Изменение очереди не подтверждено. Проверьте поле и очередь.",
            "Der Einfügebefehl wurde gesendet. Die Aktualisierung der Warteschlange konnte nicht bestätigt werden. Prüfen Sie das Feld und die Warteschlange.",
            "La commande de collage a été envoyée. La mise à jour de la file n’a pas pu être confirmée. Vérifiez le champ et la file.",
            "粘贴命令已发送，但无法确认队列已更新。请检查字段和队列。",
            "ペースト操作を送信しましたが、キューの更新を確認できませんでした。入力欄とキューを確認してください。");
        Translate("field.complete", "Paste commands sent. Check the fields.", "Команды вставки отправлены. Проверьте поля.",
            "Die Einfügebefehle wurden gesendet. Prüfen Sie die Felder.",
            "Les commandes de collage ont été envoyées. Vérifiez les champs.",
            "粘贴命令已发送。请检查各字段。", "ペースト操作を送信しました。入力欄を確認してください。");
        Translate("field.waiting", "Waiting for the paste result…", "Ждём подтверждения вставки…",
            "Warten auf das Einfügeergebnis…", "En attente du résultat du collage…",
            "正在等待粘贴结果…", "ペースト結果を待っています…");
        Translate("field.previewLimit", "Preview shows the beginning. Paste sends the full text.",
            "Здесь показано начало. Вставится весь текст.",
            "Nur der Anfang ist sichtbar. Der ganze Text wird eingefügt.",
            "Aperçu du début. Le texte entier sera collé.",
            "这里只显示开头，粘贴时会使用全文。", "冒頭のみ表示しています。全文がペーストされます。");
        Translate("field.ineligible", "Show at least two cards, all with non-empty, saved text. Use the Text filter to exclude images.",
            "Нужны хотя бы две карточки. Оставьте только сохранённый непустой текст. Убрать изображения поможет фильтр «Текст».",
            "Mindestens zwei Karten, alle mit gespeichertem, nicht leerem Text. Mit dem Textfilter lassen sich Bilder ausblenden.",
            "Affichez au moins deux cartes avec du texte enregistré et non vide. Le filtre Texte exclut les images.",
            "请仅显示两张或更多已保存的非空文本卡片。使用文本筛选器排除图片。",
            "保存済みの空でないテキストカードのみを2枚以上表示してください。テキストの絞り込みで画像を除外できます。");
    }
}
