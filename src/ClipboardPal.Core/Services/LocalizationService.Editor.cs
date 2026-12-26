namespace ClipboardPal.Core.Services;

public partial class LocalizationService
{
    /// <summary>Names capture goals, their actions, and the commands for changing existing marks.</summary>
    private static void AddEditorTranslations()
    {
        Translate(
            key: "shot.editor.still.title",
            english: "Screenshot",
            russian: "Снимок",
            german: "Screenshot",
            french: "Capture",
            chinese: "截图",
            japanese: "スクリーンショット");
        Translate(
            key: "shot.editor.still.detail",
            english: "Copy or save an image",
            russian: "Копировать или сохранить",
            german: "Bild kopieren oder speichern",
            french: "Copier ou enregistrer l’image",
            chinese: "复制或保存图片",
            japanese: "画像をコピー・保存");
        Translate(
            key: "shot.editor.still.help",
            english: "Copy a PNG or save the selected area to a file.",
            russian: "Скопируйте PNG или сохраните выбранную область в файл.",
            german: "PNG kopieren oder den Ausschnitt als Datei speichern.",
            french: "Copiez un PNG ou enregistrez la zone sélectionnée dans un fichier.",
            chinese: "复制 PNG 或将所选区域保存为文件。",
            japanese: "PNG をコピーするか、選択範囲をファイルに保存します。");
        Translate(
            key: "shot.editor.still.status",
            english: "Arrows move the area · Shift + arrows resize · Esc copies",
            russian: "Стрелки — переместить · Shift + стрелки — размер · Esc — копировать",
            german: "Pfeile: verschieben · Umschalt + Pfeile: Größe · Esc: kopieren",
            french: "Flèches : déplacer · Maj + flèches : redimensionner · Échap : copier",
            chinese: "方向键移动 · Shift + 方向键调整大小 · Esc 复制",
            japanese: "矢印で移動 · Shift + 矢印でサイズ変更 · Esc でコピー");
        Translate(
            key: "shot.editor.markup.title",
            english: "Markup",
            russian: "Разметка",
            german: "Markieren",
            french: "Annotation",
            chinese: "标注",
            japanese: "注釈");
        Translate(
            key: "shot.editor.markup.detail",
            english: "Draw, hide and edit",
            russian: "Рисовать, скрывать, править",
            german: "Zeichnen, abdecken, ändern",
            french: "Dessiner, masquer, modifier",
            chinese: "绘制、遮盖和编辑",
            japanese: "描画・目隠し・編集");
        Translate(
            key: "shot.editor.markup.help",
            english: "Draw on the selection, hide sensitive details, or edit an existing mark.",
            russian: "Рисуйте поверх выделения, скрывайте детали и исправляйте готовую разметку.",
            german: "Im Ausschnitt zeichnen, Details abdecken oder vorhandene Markierungen ändern.",
            french: "Dessinez dans la zone, masquez des détails ou modifiez une annotation.",
            chinese: "在所选区域绘制、遮盖细节或编辑已有标注。",
            japanese: "選択範囲に描画し、詳細を隠したり、既存の注釈を編集したりできます。");
        Translate(
            key: "shot.editor.markup.status",
            english: "Choose a tool · Esc copies the marked image",
            russian: "Выберите инструмент · Esc копирует снимок с разметкой",
            german: "Werkzeug wählen · Esc kopiert das markierte Bild",
            french: "Choisissez un outil · Échap copie l’image annotée",
            chinese: "选择工具 · Esc 复制标注图片",
            japanese: "ツールを選択 · Esc で注釈付き画像をコピー");
        Translate(
            key: "shot.editor.text.title",
            english: "Text",
            russian: "Текст",
            german: "Text",
            french: "Texte",
            chinese: "文字",
            japanese: "テキスト");
        Translate(
            key: "shot.editor.text.detail",
            english: "Recognize text in the image",
            russian: "Распознать текст на снимке",
            german: "Text im Bild erkennen",
            french: "Reconnaître le texte de l’image",
            chinese: "识别图片中的文字",
            japanese: "画像内の文字を認識");
        Translate(
            key: "shot.editor.text.help",
            english: "Copy recognized text, review a draft, or choose individual regions.",
            russian: "Скопируйте распознанный текст, проверьте черновик или выберите отдельные области.",
            german: "Erkannten Text kopieren, einen Entwurf prüfen oder einzelne Bereiche wählen.",
            french: "Copiez le texte reconnu, relisez un brouillon ou choisissez des zones.",
            chinese: "复制识别结果、检查草稿或选择单独区域。",
            japanese: "認識した文字のコピー、下書きの確認、個別の範囲指定ができます。");
        Translate(
            key: "shot.editor.text.status",
            english: "Choose how to recognize text · Esc copies the image",
            russian: "Выберите способ распознавания · Esc копирует снимок",
            german: "Texterkennung wählen · Esc kopiert das Bild",
            french: "Choisissez un mode de reconnaissance · Échap copie l’image",
            chinese: "选择识别方式 · Esc 复制图片",
            japanese: "認識方法を選択 · Esc で画像をコピー");
        Translate(
            key: "shot.editor.text.copy",
            english: "Copy",
            russian: "Копировать",
            german: "Kopieren",
            french: "Copier",
            chinese: "复制",
            japanese: "コピー");
        Translate(
            key: "shot.editor.text.review",
            english: "Review",
            russian: "Проверить",
            german: "Prüfen",
            french: "Relire",
            chinese: "检查",
            japanese: "確認");
        Translate(
            key: "shot.editor.text.regions",
            english: "Regions",
            russian: "По областям",
            german: "Bereiche",
            french: "Par zone",
            chinese: "分区",
            japanese: "範囲別");
        Translate(
            key: "shot.editor.record.title",
            english: "Recording",
            russian: "Запись",
            german: "Aufnahme",
            french: "Vidéo",
            chinese: "录制",
            japanese: "録画");
        Translate(
            key: "shot.editor.record.detail",
            english: "Record the selected area",
            russian: "Записать выбранную область",
            german: "Ausschnitt aufnehmen",
            french: "Filmer la zone sélectionnée",
            chinese: "录制所选区域",
            japanese: "選択範囲を録画");
        Translate(
            key: "shot.editor.record.help",
            english: "Record the live selection with its marks, or open recording options first.",
            russian: "Запишите выбранную область с разметкой или сначала откройте параметры записи.",
            german: "Den Live-Ausschnitt mit Markierungen aufnehmen oder zuerst die Aufnahmeoptionen öffnen.",
            french: "Filmez la zone en direct avec ses annotations ou ouvrez les options d’enregistrement.",
            chinese: "录制带标注的实时选区，或先打开录制选项。",
            japanese: "注釈を含めて選択範囲を録画するか、先に録画オプションを開きます。");
        Translate(
            key: "shot.editor.record.status",
            english: "Live area and marks · Esc copies a still",
            russian: "Текущая область и разметка · Esc копирует снимок",
            german: "Live-Ausschnitt mit Markierungen · Esc kopiert ein Standbild",
            french: "Zone en direct et annotations · Échap copie une image fixe",
            chinese: "实时区域与标注 · Esc 复制静态图",
            japanese: "選択範囲と注釈を録画 · Esc で静止画をコピー");
        Translate(
            key: "shot.editor.active",
            english: "Selected goal",
            russian: "Цель выбрана",
            german: "Ausgewähltes Ziel",
            french: "Objectif sélectionné",
            chinese: "已选目标",
            japanese: "選択中");
        Translate(
            key: "shot.editor.objects",
            english: "Objects",
            russian: "Объекты",
            german: "Objekte",
            french: "Objets",
            chinese: "对象",
            japanese: "オブジェクト");
        Translate(
            key: "shot.editor.mark.select",
            english: "Click a mark or use Space to select one",
            russian: "Выберите объект кликом или пробелом",
            german: "Markierung anklicken oder mit der Leertaste wählen",
            french: "Cliquez sur une annotation ou utilisez la barre d’espace",
            chinese: "点击标注或按空格键选择",
            japanese: "クリックまたは Space で注釈を選択");
        Translate(
            key: "shot.editor.mark.selected",
            english: "Drag or use arrows to move · Delete removes the mark",
            russian: "Перетащите или двигайте стрелками · Delete удаляет объект",
            german: "Ziehen oder mit Pfeilen verschieben · Entf löscht die Markierung",
            french: "Glissez ou utilisez les flèches · Suppr efface l’annotation",
            chinese: "拖动或按方向键移动 · Delete 删除标注",
            japanese: "ドラッグか矢印で移動 · Delete で注釈を削除");
        Translate(
            key: "shot.editor.delete",
            english: "Delete selected mark",
            russian: "Удалить выбранный объект",
            german: "Markierung löschen",
            french: "Supprimer l’annotation",
            chinese: "删除所选标注",
            japanese: "選択した注釈を削除");
        Translate(
            key: "shot.editor.delete.help",
            english: "Undo restores the mark in its original layer.",
            russian: "Отмена вернёт объект на прежнее место в разметке.",
            german: "Rückgängig stellt die Markierung auf ihrer ursprünglichen Ebene wieder her.",
            french: "Annuler rétablit l’annotation à sa place d’origine.",
            chinese: "撤销可将标注恢复到原来的层级。",
            japanese: "元に戻すと注釈が元の重なり順で復元されます。");
        Translate(
            key: "shot.editor.save.cancelled",
            english: "Save cancelled. Choose Save to try again.",
            russian: "Сохранение отменено. Вы можете повторить его.",
            german: "Speichern abgebrochen. Zum Wiederholen erneut speichern.",
            french: "Enregistrement annulé. Relancez l’enregistrement si besoin.",
            chinese: "已取消保存，可以再次保存。",
            japanese: "保存をキャンセルしました。もう一度保存できます。");
    }
}
