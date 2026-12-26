namespace ClipboardPal.Core.Services;

public partial class LocalizationService
{
    /// <summary>Names capture goals, their actions, and the commands for changing existing marks.</summary>
    private static void AddEditorTranslations()
    {
        Translate("shot.editor.still.title", "Screenshot", "Снимок", "Screenshot", "Capture", "截图", "スクリーンショット");
        Translate("shot.editor.still.detail", "Copy or save an image", "Копировать или сохранить", "Bild kopieren oder speichern", "Copier ou enregistrer l’image", "复制或保存图片", "画像をコピー・保存");
        Translate("shot.editor.still.help", "Copy a PNG or save the selected area to a file.", "Скопируйте PNG или сохраните выбранную область в файл.", "PNG kopieren oder den Ausschnitt als Datei speichern.", "Copiez un PNG ou enregistrez la zone sélectionnée dans un fichier.", "复制 PNG 或将所选区域保存为文件。", "PNG をコピーするか、選択範囲をファイルに保存します。");
        Translate("shot.editor.still.status", "Arrows move the area · Shift + arrows resize · Esc copies", "Стрелки — переместить · Shift + стрелки — размер · Esc — копировать", "Pfeile: verschieben · Umschalt + Pfeile: Größe · Esc: kopieren", "Flèches : déplacer · Maj + flèches : redimensionner · Échap : copier", "方向键移动 · Shift + 方向键调整大小 · Esc 复制", "矢印で移動 · Shift + 矢印でサイズ変更 · Esc でコピー");
        Translate("shot.editor.markup.title", "Markup", "Разметка", "Markieren", "Annotation", "标注", "注釈");
        Translate("shot.editor.markup.detail", "Draw, hide and edit", "Рисовать, скрывать, править", "Zeichnen, abdecken, ändern", "Dessiner, masquer, modifier", "绘制、遮盖和编辑", "描画・目隠し・編集");
        Translate("shot.editor.markup.help", "Draw on the selection, hide sensitive details, or edit an existing mark.", "Рисуйте поверх выделения, скрывайте детали и исправляйте готовую разметку.", "Im Ausschnitt zeichnen, Details abdecken oder vorhandene Markierungen ändern.", "Dessinez dans la zone, masquez des détails ou modifiez une annotation.", "在所选区域绘制、遮盖细节或编辑已有标注。", "選択範囲に描画し、詳細を隠したり、既存の注釈を編集したりできます。");
        Translate("shot.editor.markup.status", "Choose a tool · Esc copies the marked image", "Выберите инструмент · Esc копирует снимок с разметкой", "Werkzeug wählen · Esc kopiert das markierte Bild", "Choisissez un outil · Échap copie l’image annotée", "选择工具 · Esc 复制标注图片", "ツールを選択 · Esc で注釈付き画像をコピー");
        Translate("shot.editor.text.title", "Text", "Текст", "Text", "Texte", "文字", "テキスト");
        Translate("shot.editor.text.detail", "Recognize text in the image", "Распознать текст на снимке", "Text im Bild erkennen", "Reconnaître le texte de l’image", "识别图片中的文字", "画像内の文字を認識");
        Translate("shot.editor.text.help", "Copy recognized text, review a draft, or choose individual regions.", "Скопируйте распознанный текст, проверьте черновик или выберите отдельные области.", "Erkannten Text kopieren, einen Entwurf prüfen oder einzelne Bereiche wählen.", "Copiez le texte reconnu, relisez un brouillon ou choisissez des zones.", "复制识别结果、检查草稿或选择单独区域。", "認識した文字のコピー、下書きの確認、個別の範囲指定ができます。");
        Translate("shot.editor.text.status", "Choose how to recognize text · Esc copies the image", "Выберите способ распознавания · Esc копирует снимок", "Texterkennung wählen · Esc kopiert das Bild", "Choisissez un mode de reconnaissance · Échap copie l’image", "选择识别方式 · Esc 复制图片", "認識方法を選択 · Esc で画像をコピー");
        Translate("shot.editor.text.copy", "Copy", "Копировать", "Kopieren", "Copier", "复制", "コピー");
        Translate("shot.editor.text.review", "Review", "Проверить", "Prüfen", "Relire", "检查", "確認");
        Translate("shot.editor.text.regions", "Regions", "По областям", "Bereiche", "Par zone", "分区", "範囲別");
        Translate("shot.editor.record.title", "Recording", "Запись", "Aufnahme", "Vidéo", "录制", "録画");
        Translate("shot.editor.record.detail", "Record the selected area", "Записать выбранную область", "Ausschnitt aufnehmen", "Filmer la zone sélectionnée", "录制所选区域", "選択範囲を録画");
        Translate("shot.editor.record.help", "Record the live selection with its marks, or open recording options first.", "Запишите выбранную область с разметкой или сначала откройте параметры записи.", "Den Live-Ausschnitt mit Markierungen aufnehmen oder zuerst die Aufnahmeoptionen öffnen.", "Filmez la zone en direct avec ses annotations ou ouvrez les options d’enregistrement.", "录制带标注的实时选区，或先打开录制选项。", "注釈を含めて選択範囲を録画するか、先に録画オプションを開きます。");
        Translate("shot.editor.record.status", "Live area and marks · Esc copies a still", "Текущая область и разметка · Esc копирует снимок", "Live-Ausschnitt mit Markierungen · Esc kopiert ein Standbild", "Zone en direct et annotations · Échap copie une image fixe", "实时区域与标注 · Esc 复制静态图", "選択範囲と注釈を録画 · Esc で静止画をコピー");
        Translate("shot.editor.active", "Selected goal", "Цель выбрана", "Ausgewähltes Ziel", "Objectif sélectionné", "已选目标", "選択中");
        Translate("shot.editor.objects", "Objects", "Объекты", "Objekte", "Objets", "对象", "オブジェクト");
        Translate("shot.editor.mark.select", "Click a mark or use Space to select one", "Выберите объект кликом или пробелом", "Markierung anklicken oder mit der Leertaste wählen", "Cliquez sur une annotation ou utilisez la barre d’espace", "点击标注或按空格键选择", "クリックまたは Space で注釈を選択");
        Translate("shot.editor.mark.selected", "Drag or use arrows to move · Delete removes the mark", "Перетащите или двигайте стрелками · Delete удаляет объект", "Ziehen oder mit Pfeilen verschieben · Entf löscht die Markierung", "Glissez ou utilisez les flèches · Suppr efface l’annotation", "拖动或按方向键移动 · Delete 删除标注", "ドラッグか矢印で移動 · Delete で注釈を削除");
        Translate("shot.editor.delete", "Delete selected mark", "Удалить выбранный объект", "Markierung löschen", "Supprimer l’annotation", "删除所选标注", "選択した注釈を削除");
        Translate("shot.editor.delete.help", "Undo restores the mark in its original layer.", "Отмена вернёт объект на прежнее место в разметке.", "Rückgängig stellt die Markierung auf ihrer ursprünglichen Ebene wieder her.", "Annuler rétablit l’annotation à sa place d’origine.", "撤销可将标注恢复到原来的层级。", "元に戻すと注釈が元の重なり順で復元されます。");
        Translate("shot.editor.save.cancelled", "Save cancelled. Choose Save to try again.", "Сохранение отменено. Вы можете повторить его.", "Speichern abgebrochen. Zum Wiederholen erneut speichern.", "Enregistrement annulé. Relancez l’enregistrement si besoin.", "已取消保存，可以再次保存。", "保存をキャンセルしました。もう一度保存できます。");
    }
}
