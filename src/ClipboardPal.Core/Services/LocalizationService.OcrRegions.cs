namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels, instructions and recognition outcomes for screenshot regions in all supported languages.</summary>
    private static void AddOcrRegionsTranslations()
    {
        Translate("shot.ocr.zones.short", "Text", "Текст", "Text", "Texte", "文字", "テキスト");
        Translate("shot.ocr.zones.open", "By region", "По областям", "Nach Bereichen", "Par zone", "按区域", "範囲ごとに");
        Translate("shot.ocr.zones.title", "Text from regions", "Текст по областям", "Text aus Bereichen", "Texte par zone", "分区文字识别", "範囲ごとのテキスト");
        Translate("shot.ocr.zones.tip",
            "Select several parts of the screenshot and combine their text in the order you want.",
            "Выделите несколько частей снимка и соберите текст в нужном порядке.",
            "Wählen Sie mehrere Bereiche im Screenshot aus und fügen Sie den Text in der gewünschten Reihenfolge zusammen.",
            "Sélectionnez plusieurs zones de la capture et assemblez leur texte dans l’ordre souhaité.",
            "在截图中选择多个区域，按所需顺序合并文字。",
            "スクリーンショットで複数の範囲を選び、好きな順序でテキストをまとめます。");
        Translate("shot.ocr.zones.help",
            "Draw boxes around parts of the screenshot in reading order.",
            "Обведите фрагменты на снимке в порядке чтения.",
            "Ziehen Sie in Lesereihenfolge Rahmen um die gewünschten Bereiche.",
            "Encadrez les zones de la capture dans l’ordre de lecture.",
            "按阅读顺序在截图上框选各个区域。",
            "読みたい順にスクリーンショット上の範囲を囲んでください。");
        Translate("shot.ocr.zones.keys",
            "Scroll to zoom · Arrows move the box · Delete removes it",
            "Колесо — масштаб · Стрелки сдвигают рамку · Delete удаляет её",
            "Mausrad zoomt · Pfeiltasten verschieben den Rahmen · Entf löscht ihn",
            "Molette pour zoomer · Flèches pour déplacer le cadre · Suppr pour le retirer",
            "滚轮缩放 · 方向键移动选框 · Delete 删除选框",
            "ホイールで拡大縮小 · 矢印キーで枠を移動 · Delete で枠を削除");
        Translate("shot.ocr.zones.add",
            "Add box (Space). Move with arrows, resize with Shift + arrows. Hold Alt for 10 pixels.",
            "Добавить рамку (пробел). Стрелки сдвигают, Shift + стрелки меняют размер. С Alt шаг 10 пикселей.",
            "Rahmen hinzufügen (Leertaste). Pfeile bewegen, Umschalt + Pfeile ändern die Größe. Alt für 10 Pixel.",
            "Ajouter un cadre (espace). Flèches pour déplacer, Maj + flèches pour redimensionner. Alt pour 10 pixels.",
            "添加选框（空格键）。方向键移动，Shift + 方向键调整大小。按住 Alt 每次调整 10 像素。",
            "枠を追加（スペース）。矢印キーで移動、Shift + 矢印キーでサイズ変更。Alt を押すと 10 ピクセル単位。");
        Translate("shot.ocr.zones.fit", "Fit", "Вписать", "Einpassen", "Ajuster", "适应窗口", "画面に合わせる");
        Translate("shot.ocr.zones.zoomIn", "Zoom in", "Увеличить", "Vergrößern", "Agrandir", "放大", "拡大");
        Translate("shot.ocr.zones.zoomOut", "Zoom out", "Уменьшить", "Verkleinern", "Réduire", "缩小", "縮小");
        Translate("shot.ocr.zones.canvas", "Select regions on the screenshot", "Выделение областей на снимке",
            "Bereiche im Screenshot auswählen", "Sélection des zones sur la capture", "在截图上选择区域", "スクリーンショット上の範囲選択");
        Translate("shot.ocr.zones.order", "Reading order", "Порядок чтения", "Lesereihenfolge", "Ordre de lecture", "阅读顺序", "読み取り順序");
        Translate("shot.ocr.zones.count", "{0} of {1}", "{0} из {1}", "{0} von {1}", "{0} sur {1}", "{0} / {1}", "{0} / {1}");
        Translate("shot.ocr.zones.item", "Region {0}", "Область {0}", "Bereich {0}", "Zone {0}", "区域 {0}", "範囲 {0}");
        Translate("shot.ocr.zones.up", "Move region up", "Переместить область выше", "Bereich nach oben verschieben",
            "Déplacer la zone vers le haut", "上移区域", "範囲を上へ移動");
        Translate("shot.ocr.zones.down", "Move region down", "Переместить область ниже", "Bereich nach unten verschieben",
            "Déplacer la zone vers le bas", "下移区域", "範囲を下へ移動");
        Translate("shot.ocr.zones.remove", "Remove region", "Удалить область", "Bereich entfernen", "Supprimer la zone", "删除区域", "範囲を削除");
        Translate("shot.ocr.zones.separator", "Separator", "Разделитель", "Trennzeichen", "Séparateur", "分隔符", "区切り");
        Translate("shot.ocr.zones.line", "New line", "Новая строка", "Zeilenumbruch", "Saut de ligne", "换行", "改行");
        Translate("shot.ocr.zones.space", "Space", "Пробел", "Leerzeichen", "Espace", "空格", "スペース");
        Translate("shot.ocr.zones.paragraph", "Blank line", "Пустая строка", "Leerzeile", "Ligne vide", "空行", "空行");
        Translate("shot.ocr.zones.tab", "Tab", "Табуляция", "Tabulator", "Tabulation", "制表符", "タブ");
        Translate("shot.ocr.zones.recognize", "Recognize text", "Распознать", "Text erkennen", "Reconnaître le texte", "识别文字", "文字を認識");
        Translate("shot.ocr.zones.retry", "Retry", "Повторить", "Erneut versuchen", "Réessayer", "重试", "再試行");
        Translate("shot.ocr.zones.use", "Combine text", "Собрать текст", "Text zusammenfügen", "Assembler le texte", "合并文字", "テキストを結合");
        Translate("shot.ocr.zones.stop", "Stop", "Остановить", "Anhalten", "Arrêter", "停止", "停止");
        Translate("shot.ocr.zones.back", "Back", "Назад", "Zurück", "Retour", "返回", "戻る");
        Translate("shot.ocr.zones.loading", "Preparing screenshot…", "Подготовка снимка…", "Screenshot wird vorbereitet…",
            "Préparation de la capture…", "正在准备截图…", "スクリーンショットを準備中…");
        Translate("shot.ocr.zones.imageError",
            "The screenshot is unavailable or too large to select regions.",
            "Снимок недоступен или слишком велик для выделения областей.",
            "Der Screenshot ist nicht verfügbar oder zu groß, um Bereiche auszuwählen.",
            "La capture est indisponible ou trop grande pour y sélectionner des zones.",
            "截图不可用或太大，无法选择区域。",
            "スクリーンショットが利用できないか、大きすぎて範囲を選択できません。");
        Translate("shot.ocr.zones.invalid",
            "Check the region’s size and make sure it does not duplicate another region.",
            "Проверьте размер области и убедитесь, что она не дублирует другую.",
            "Prüfen Sie die Größe des Bereichs und stellen Sie sicher, dass er nicht mit einem anderen identisch ist.",
            "Vérifiez la taille de la zone et assurez-vous qu’elle ne fait pas doublon avec une autre.",
            "请检查区域大小，并确认它与其他区域不重复。",
            "範囲の大きさを確認し、ほかの範囲と同じになっていないか確かめてください。");
        Translate("shot.ocr.zones.limit", "Region limit reached ({0}).", "Достигнут лимит областей ({0}).",
            "Höchstzahl der Bereiche erreicht ({0}).", "Nombre maximal de zones atteint ({0}).", "已达到区域数量上限（{0}）。", "範囲数が上限（{0}）に達しました。");
        Translate("shot.ocr.zones.progress", "Recognizing {0} of {1}…", "Распознаём {0} из {1}…",
            "Texterkennung in Bereich {0} von {1}…", "Reconnaissance de la zone {0} sur {1}…", "正在识别第 {0} 个区域，共 {1} 个…", "{0} / {1} 番目の範囲を認識中…");
        Translate("shot.ocr.zones.stopped",
            "Recognition stopped. Completed results are still in this window.",
            "Распознавание остановлено. Готовые результаты сохранены в этом окне.",
            "Texterkennung angehalten. Die bisherigen Ergebnisse bleiben in diesem Fenster erhalten.",
            "La reconnaissance est arrêtée. Les résultats obtenus restent dans cette fenêtre.",
            "识别已停止。已有的结果仍保留在此窗口。",
            "認識を停止しました。認識済みの結果はこのウィンドウに残っています。");
        Translate("shot.ocr.zones.reduce",
            "Too much text. Shrink or remove a region.",
            "Слишком много текста. Уменьшите или удалите одну из областей.",
            "Zu viel Text. Verkleinern oder entfernen Sie einen Bereich.",
            "Texte trop long. Réduisez ou supprimez une zone.",
            "文字过多。请缩小或删除一个区域。",
            "文字が多すぎます。範囲を縮小するか削除してください。");
        Translate("shot.ocr.zones.partial",
            "Try recognition again or remove regions without text.",
            "Повторите распознавание или удалите области без текста.",
            "Starten Sie die Texterkennung erneut oder entfernen Sie Bereiche ohne Text.",
            "Relancez la reconnaissance ou supprimez les zones sans texte.",
            "请重试识别，或删除没有文字的区域。",
            "認識をやり直すか、テキストのない範囲を削除してください。");
        Translate("shot.ocr.zones.ready",
            "Check the order and choose a separator.",
            "Проверьте порядок и выберите разделитель.",
            "Prüfen Sie die Reihenfolge und wählen Sie ein Trennzeichen.",
            "Vérifiez l’ordre et choisissez un séparateur.",
            "请检查顺序并选择分隔符。",
            "順序を確認し、区切りを選んでください。");
        Translate("shot.ocr.zones.status.Pending", "Queued", "В очереди", "In der Warteschlange", "En attente", "排队中", "待機中");
        Translate("shot.ocr.zones.status.Running", "Recognizing…", "Распознаём…", "Texterkennung läuft…", "Reconnaissance…", "识别中…", "認識中…");
        Translate("shot.ocr.zones.status.Recognized", "Done", "Готово", "Fertig", "Terminé", "已完成", "完了");
        Translate("shot.ocr.zones.status.Unavailable", "OCR unavailable", "OCR недоступно", "Texterkennung nicht verfügbar",
            "Reconnaissance indisponible", "文字识别不可用", "文字認識を利用できません");
        Translate("shot.ocr.zones.status.Empty", "No text", "Нет текста", "Kein Text", "Aucun texte", "无文字", "テキストなし");
        Translate("shot.ocr.zones.status.Failed", "Error", "Ошибка", "Fehler", "Erreur", "出错", "エラー");
        Translate("shot.ocr.zones.status.TooLong", "Too much text", "Слишком много текста", "Zu viel Text", "Texte trop long", "文字过多", "テキストが多すぎます");
        Translate("shot.ocr.zones.replace", "Replace", "Заменить", "Ersetzen", "Remplacer", "替换", "置き換え");
        Translate("shot.ocr.zones.append", "Append", "Добавить", "Anhängen", "Ajouter", "追加", "末尾に追加");
        Translate("shot.ocr.zones.candidate",
            "Text from the selected regions. Replace the draft or add the text at the end.",
            "Текст из областей. Замените черновик или добавьте текст в конец.",
            "Text aus den ausgewählten Bereichen. Ersetzen Sie den Entwurf oder hängen Sie den Text an.",
            "Texte des zones sélectionnées. Remplacez le brouillon ou ajoutez le texte à la fin.",
            "这是所选区域的文字。可替换草稿，也可将文字追加到末尾。",
            "選択範囲から読み取ったテキストです。下書きを置き換えるか、末尾に追加してください。");
        Translate("shot.ocr.zones.timeout",
            "Recognition timed out. You can continue with the remaining regions.",
            "Время ожидания истекло. Можно продолжить с оставшихся областей.",
            "Das Zeitlimit wurde erreicht. Sie können mit den übrigen Bereichen fortfahren.",
            "Le délai de reconnaissance a expiré. Vous pouvez reprendre avec les zones restantes.",
            "识别超时。可以继续识别剩余区域。",
            "認識が時間切れになりました。残りの範囲から再開できます。");
    }
}
