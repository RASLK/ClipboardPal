namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Provides localized clip metadata, panel commands and action feedback.</summary>
    static partial void AddPanelTranslations()
    {
        Translate("panel.menu.card", "Card actions", "Действия с карточкой", "Kartenaktionen",
            "Actions sur la carte", "卡片操作", "カードの操作");
        Translate("panel.menu.library", "Lists and templates", "Списки и шаблоны", "Listen und Vorlagen",
            "Listes et modèles", "列表和模板", "リストとテンプレート");
        Translate("toast.cleared", "Moved to trash ({0})", "В корзине ({0})", "In den Papierkorb verschoben ({0})",
            "Dans la corbeille ({0})", "已移至回收站（{0}）", "ごみ箱に移動しました（{0} 件）");
        Translate("toast.undo", "Undo", "Отменить", "Rückgängig", "Annuler", "撤销", "元に戻す");
        Translate("toast.undoPartial", "Still in trash due to duplicates or the history limit ({0})",
            "Дубликаты или лимит истории. В корзине осталось {0}.",
            "Wegen Duplikaten oder des Verlaufslimits noch im Papierkorb ({0})",
            "Doublons ou limite de l’historique. Éléments restés dans la corbeille ({0})",
            "因内容重复或历史记录已满，仍在回收站中（{0}）", "重複または履歴の上限により、ごみ箱に {0} 件残っています。");
        Translate("toast.queueEdited", "History restored. Your queue edits were kept.",
            "История восстановлена. Изменения в очереди сохранены.",
            "Verlauf wiederhergestellt. Änderungen an der Warteschlange bleiben erhalten.",
            "Historique restauré. Les modifications de la file sont conservées.",
            "已恢复历史记录并保留队列更改。", "履歴を元に戻し、キューの変更は維持しました。");
        Translate("tip.trash.move", "Move to trash", "В корзину", "In den Papierkorb verschieben",
            "Mettre à la corbeille", "移至回收站", "ごみ箱に移動");
        Translate("type.text", "Text", "Текст", "Text", "Texte", "文本", "テキスト");
        Translate("type.image", "Image", "Изображение", "Bild", "Image", "图片", "画像");
        Translate("type.link", "Link", "Ссылка", "Link", "Lien", "链接", "リンク");
        Translate("panel.layout.title", "Panel view", "Вид панели", "Panelansicht", "Affichage du panneau", "面板视图", "パネルの表示");
        Translate("panel.layout.cards", "Cards", "Карточки", "Karten", "Cartes", "卡片", "カード");
        Translate("panel.layout.rows", "Compact rows", "Компактные строки", "Kompakte Zeilen", "Lignes compactes", "紧凑列表", "コンパクトな一覧");
        Translate("panel.layout.preview", "Split preview", "С предпросмотром", "Geteilte Vorschau", "Aperçu scindé", "分栏预览", "分割プレビュー");
        Translate("panel.layout.showClip", "Preview this clip", "Посмотреть клип", "Clip-Vorschau anzeigen", "Afficher l’aperçu de l’élément", "预览此条记录", "このクリップをプレビュー");
        Translate("panel.layout.imageUnavailable", "Image unavailable", "Изображение недоступно", "Bild nicht verfügbar", "Image indisponible", "图片不可用", "画像を表示できません");
        Translate("time.now", "just now", "только что", "gerade eben", "à l’instant", "刚刚", "たった今");
        Translate("time.min", "{0} min ago", "{0} мин назад", "vor {0} Min.", "il y a {0} min", "{0} 分钟前", "{0} 分前");
        Translate("time.now.short", "now", "сейчас", "jetzt", "à l’instant", "刚刚", "たった今");
        Translate("time.min.short", "{0} min", "{0} мин", "{0} Min.", "{0} min", "{0} 分钟", "{0} 分");
        Translate("time.yesterday", "yesterday {0}", "вчера {0}", "gestern {0}", "hier à {0}", "昨天 {0}", "昨日 {0}");
        Translate("panel.command.find", "Search clips", "Поиск по клипам", "Clips suchen", "Rechercher des éléments", "搜索剪贴记录", "クリップを検索");
        Translate("panel.command.pasteText", "Paste as text", "Вставить как текст", "Als Text einfügen", "Coller en texte", "以文本粘贴", "テキストとして貼り付け");
        Translate("panel.action.copy", "Copy", "Копировать", "Kopieren", "Copier", "复制", "コピー");
        Translate("panel.action.draft", "Edit a copy", "В черновик", "Kopie bearbeiten", "Modifier une copie", "编辑副本", "コピーを編集");
        Translate("panel.command.copy", "Copy to clipboard", "Скопировать в буфер", "In die Zwischenablage kopieren", "Copier dans le presse-papiers", "复制到剪贴板", "クリップボードにコピー");
        Translate("panel.command.unpin", "Unpin", "Открепить", "Loslösen", "Désépingler", "取消固定", "固定を解除");
        Translate("panel.command.restore", "Restore clip", "Восстановить клип", "Clip wiederherstellen", "Restaurer l’élément", "恢复剪贴记录", "クリップを復元");
        Translate("panel.command.palette", "Commands", "Команды", "Befehle", "Commandes", "命令", "コマンド");
        Translate("panel.command.filter", "Find a command", "Найти команду", "Befehl suchen", "Rechercher une commande", "查找命令", "コマンドを検索");
        Translate("panel.command.empty", "No matching commands", "Подходящих команд нет", "Keine passenden Befehle", "Aucune commande correspondante", "没有匹配的命令", "一致するコマンドがありません");
        Translate("panel.command.run", "Run", "Выполнить", "Ausführen", "Exécuter", "执行", "実行");
        Translate("panel.command.layout", "Switch panel view", "Сменить вид панели", "Panelansicht wechseln", "Changer la vue du panneau", "切换面板视图", "パネル表示を切り替え");
        Translate("panel.command.compare", "Compare two marked clips", "Сравнить две отмеченные карточки", "Zwei markierte Clips vergleichen", "Comparer deux éléments marqués", "比较两条已标记记录", "マークした2件を比較");
        Translate("panel.command.front", "Move to front of queue", "В начало очереди", "An den Anfang der Warteschlange", "Placer en tête de file", "移到队首", "キューの先頭へ");
        Translate("panel.command.up", "Move up in queue", "Выше в очереди", "In der Warteschlange nach oben", "Monter dans la file", "在队列中上移", "キュー内で上へ");
        Translate("panel.command.down", "Move down in queue", "Ниже в очереди", "In der Warteschlange nach unten", "Descendre dans la file", "在队列中下移", "キュー内で下へ");
        Translate("panel.command.noOcr", "No recognized text is available for this image.", "Для этого изображения пока нет распознанного текста.",
            "Für dieses Bild ist kein erkannter Text verfügbar.", "Aucun texte reconnu pour cette image.", "此图片没有可用的识别文本。", "この画像には認識されたテキストがありません。");
        Translate("panel.command.noText", "This clip has no text to paste.", "В этом клипе нет текста для вставки.",
            "Dieser Clip enthält keinen Text zum Einfügen.", "Cet élément ne contient aucun texte à coller.", "此剪贴记录没有可粘贴的文本。", "このクリップには貼り付けるテキストがありません。");
        Translate("panel.command.releaseModifiers", "Release the modifier keys and try again.", "Отпустите клавиши-модификаторы и повторите попытку.",
            "Lassen Sie die Modifikatortasten los und versuchen Sie es erneut.", "Relâchez les touches de modification et réessayez.",
            "松开修饰键后重试。", "修飾キーを離してから、もう一度お試しください。");
    }
}
