namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Keeps capture state and the live-recording warning explicit in every supported language.</summary>
    static partial void AddCaptureTranslations()
    {
        Translate("shot.mp4.unavailable", "MP4 needs an absolute local ffmpeg path in CLIPBOARDPAL_FFMPEG.",
            "Для MP4 укажите абсолютный путь к локальному ffmpeg в CLIPBOARDPAL_FFMPEG.",
            "Für MP4 den absoluten lokalen ffmpeg-Pfad in CLIPBOARDPAL_FFMPEG angeben.",
            "Pour le MP4, indiquez le chemin local absolu de ffmpeg dans CLIPBOARDPAL_FFMPEG.",
            "MP4 需要在 CLIPBOARDPAL_FFMPEG 中设置本地 ffmpeg 的绝对路径。",
            "MP4 には CLIPBOARDPAL_FFMPEG にローカルの ffmpeg の絶対パスを設定してください。");
        Translate("shot.mp4.failed", "MP4 encoding failed. Verify that your ffmpeg includes libx264.",
            "Не удалось записать MP4. Проверьте, что ffmpeg поддерживает libx264.",
            "MP4 konnte nicht kodiert werden. Prüfen Sie, ob ffmpeg libx264 unterstützt.",
            "L’encodage MP4 a échoué. Vérifiez que ffmpeg prend en charge libx264.",
            "MP4 编码失败。请确认 ffmpeg 支持 libx264。",
            "MP4 のエンコードに失敗しました。ffmpeg が libx264 に対応しているか確認してください。");
        Translate("shot.mp4.startFailed", "Could not start the configured ffmpeg for MP4.",
            "Не удалось запустить настроенный ffmpeg для MP4.",
            "Das für MP4 konfigurierte ffmpeg konnte nicht gestartet werden.",
            "Impossible de lancer le ffmpeg configuré pour le MP4.",
            "无法启动为 MP4 配置的 ffmpeg。", "MP4 用に設定した ffmpeg を起動できませんでした。");
        Translate("shot.mp4.preparing", "MP4 · Preparing", "MP4 · Подготовка", "MP4 · Vorbereitung",
            "MP4 · Préparation", "MP4 · 准备中", "MP4 · 準備中");
        Translate("shot.selection.repeat", "Last area", "Прошлая область", "Letzter Bereich", "Dernière zone", "上次的区域", "前回の範囲");
        Translate("shot.selection.repeat.hint", "Reuse the last confirmed area for a new capture.",
            "Выбрать последнюю подтверждённую область для нового снимка.", "Den zuletzt bestätigten Bereich für eine neue Aufnahme verwenden.",
            "Réutiliser la dernière zone validée pour une nouvelle capture.", "在新截图中使用上次确认的区域。", "前回確定した範囲で新しく撮影します。");
        Translate("shot.selection.clippedMarks", "Part of the marked area is outside the editor. Restore the window size to continue.",
            "Часть области с пометками за пределами редактора. Восстановите размер окна, чтобы продолжить.",
            "Ein Teil des markierten Bereichs liegt außerhalb des Editors. Stellen Sie die Fenstergröße wieder her.",
            "Une partie de la zone annotée dépasse de l’éditeur. Rétablissez la taille de la fenêtre pour continuer.",
            "标注区域的一部分超出了编辑器。请恢复窗口大小后继续。",
            "注釈のある領域の一部がエディターの外にあります。ウィンドウのサイズを元に戻してください。");
        Translate("shot.selection.displayChanged", "Display changed. Start a new capture.",
            "Экран изменился. Запустите новый снимок.", "Bildschirm geändert. Neue Aufnahme starten.",
            "L’écran a changé. Lancez une nouvelle capture.", "显示器有变化，请重新开始截图。", "ディスプレイが変わりました。撮影をやり直してください。");
        Translate("shot.selection.precision", "Adjust area", "Точная настройка рамки", "Bereich anpassen",
            "Ajuster la zone", "微调选区", "範囲を微調整");
        Translate("shot.selection.precision.hint", "Move or resize the area, choose a ratio or lock its size.",
            "Сдвиньте рамку, измените размер, выберите пропорции или зафиксируйте размер.",
            "Bereich verschieben, Größe ändern, Seitenverhältnis wählen oder Größe fixieren.",
            "Déplacez ou redimensionnez la zone, choisissez un format ou verrouillez sa taille.",
            "移动或调整选区，选择宽高比或锁定大小。", "範囲の移動やサイズ変更、縦横比の選択、サイズの固定ができます。");
        Translate("shot.selection.constraint.mode", "Size and ratio", "Размер и пропорции", "Größe und Seitenverhältnis",
            "Taille et proportions", "尺寸与宽高比", "サイズと縦横比");
        Translate("shot.selection.constraint.free", "Free", "Свободно", "Frei", "Libre", "自由", "自由");
        Translate("shot.selection.constraint.fixed", "Fixed size", "Точный размер", "Feste Größe",
            "Taille fixe", "固定尺寸", "固定サイズ");
        Translate("shot.selection.constraint.width", "Width", "Ширина", "Breite", "Largeur", "宽度", "幅");
        Translate("shot.selection.constraint.height", "Height", "Высота", "Höhe", "Hauteur", "高度", "高さ");
        Translate("shot.selection.constraint.apply", "Apply", "Применить", "Anwenden", "Appliquer", "应用", "適用");
        Translate("shot.selection.constraint.px", "px", "пикс.", "px", "px", "像素", "px");
        Translate("shot.selection.constraint.screenPx", "screen px", "пикс. экрана", "Bildschirm-Pixel",
            "px écran", "屏幕像素", "画面ピクセル");
        Translate("shot.selection.constraint.pt", "pt", "пт", "pt", "pts", "点", "pt");
        Translate("shot.selection.constraint.range", "Enter whole numbers between {0} × {1} and {2} × {3} {4}.",
            "Введите целые значения от {0} × {1} до {2} × {3} {4}.",
            "Ganze Zahlen zwischen {0} × {1} und {2} × {3} {4} eingeben.",
            "Saisissez des nombres entiers de {0} × {1} à {2} × {3} {4}.",
            "请输入 {0} × {1} 到 {2} × {3} {4} 之间的整数。", "{0} × {1} から {2} × {3} {4} までの整数を入力してください。");
        Translate("shot.selection.constraint.unavailable", "A fixed size or ratio is unavailable for this frame or display.",
            "Для этого кадра или экрана нельзя задать точный размер или пропорции.",
            "Für dieses Bild oder diesen Bildschirm ist keine feste Größe oder kein festes Seitenverhältnis verfügbar.",
            "La taille ou les proportions fixes sont indisponibles pour cette image ou cet écran.",
            "当前画面或显示器不支持固定尺寸或宽高比。", "このフレームまたはディスプレイではサイズや縦横比を固定できません。");
        Translate("shot.selection.constraint.ratioUnavailable", "The current selection is too small for this ratio.",
            "Текущая область слишком мала для этих пропорций.",
            "Die aktuelle Auswahl ist für dieses Seitenverhältnis zu klein.",
            "La zone sélectionnée est trop petite pour ces proportions.",
            "当前选区太小，无法应用此宽高比。", "現在の選択範囲が小さいため、この縦横比を適用できません。");
        Translate("shot.selection.constraint.fixedHint", "Fixed at {0} × {1} {2}. Drag or use arrows to move the area.",
            "Размер зафиксирован на {0} × {1} {2}. Перетащите рамку или сдвиньте её стрелками.",
            "Auf {0} × {1} {2} fixiert. Den Bereich ziehen oder mit den Pfeiltasten verschieben.",
            "Taille fixée à {0} × {1} {2}. Déplacez la zone à la souris ou avec les touches fléchées.",
            "尺寸固定为 {0} × {1} {2}。拖动或按方向键移动选区。",
            "サイズは {0} × {1} {2} に固定されています。ドラッグまたは矢印キーで範囲を移動できます。");
        Translate("shot.selection.constraint.ratioHint", "Ratio {0}. Resize with the handles or Shift + arrow keys.",
            "Пропорции {0}. Меняйте размер за края рамки или с помощью Shift и стрелок.",
            "Seitenverhältnis {0}. Mit den Griffen oder Umschalt- und Pfeiltasten die Größe ändern.",
            "Proportions {0}. Redimensionnez avec les poignées ou Maj et les touches fléchées.",
            "宽高比 {0}。拖动控制点或按 Shift 加方向键调整大小。",
            "縦横比は {0} です。ハンドルをドラッグするか、Shift キーと矢印キーでサイズを変更できます。");
        Translate("shot.loupe", "Pixel loupe", "Пиксельная лупа", "Pixellupe", "Loupe de pixels", "像素放大镜", "ピクセルルーペ");
        Translate("shot.loupe.hint", "Magnify pixels at the pointer or the corner you adjust.",
            "Увеличивает пиксели под указателем или у угла, который вы двигаете.",
            "Vergrößert die Pixel am Zeiger oder an der Ecke, die Sie anpassen.",
            "Agrandit les pixels sous le pointeur ou au coin que vous ajustez.",
            "放大指针下或正在调整的角上的像素。",
            "ポインターの下や調整中の角のピクセルを拡大します。");
        Translate("shot.loupe.frozen", "To use the loupe, choose At shortcut or Freeze now in the frame controls.",
            "Для лупы выберите «При вызове» или «Заморозить сейчас» в настройках кадра.",
            "Für die Lupe in der Bildauswahl „Bei Aufruf“ oder „Jetzt einfrieren“ wählen.",
            "Pour utiliser la loupe, choisissez « Au raccourci » ou « Figer maintenant » dans les options de l’image.",
            "要使用放大镜，请在画面选项中选择「快捷键时」或「立即冻结」。",
            "ルーペを使うには、フレームの設定で「起動時」か「今すぐ固定」を選びます。");
        Translate("shot.loupe.select", "Switch to the selection tool to use the loupe.",
            "Переключитесь на выделение, чтобы использовать лупу.",
            "Zum Verwenden der Lupe zum Auswahlwerkzeug wechseln.",
            "Pour utiliser la loupe, passez à l’outil de sélection.",
            "切换到选择工具即可使用放大镜。",
            "ルーペを使うには選択ツールに切り替えてください。");
        Translate("shot.loupe.geometry", "The loupe needs a frozen frame that matches this display.",
            "Для лупы нужен замороженный кадр, который соответствует этому экрану.",
            "Die Lupe benötigt ein eingefrorenes Bild, das zu diesem Bildschirm passt.",
            "La loupe nécessite une image figée qui correspond à cet écran.",
            "放大镜需要与此显示器匹配的冻结画面。",
            "ルーペには、このディスプレイに対応する固定フレームが必要です。");
        Translate("shot.loupe.image", "The frozen frame is too large or could not be read at full resolution.",
            "Замороженный кадр слишком большой или его не удалось прочитать в исходном разрешении.",
            "Das eingefrorene Bild ist zu groß oder konnte nicht in voller Auflösung gelesen werden.",
            "L’image figée est trop grande ou n’a pas pu être lue en pleine résolution.",
            "冻结画面过大或无法以原始分辨率读取。",
            "固定フレームが大きすぎるか、元の解像度で読み取れませんでした。");
        Translate("shot.loupe.redaction", "The loupe is unavailable while areas are redacted.",
            "Лупа недоступна, пока на снимке есть скрытые области.",
            "Die Lupe ist bei geschwärzten Bereichen nicht verfügbar.",
            "La loupe est indisponible lorsque des zones sont masquées.",
            "有遮盖区域时无法使用放大镜。",
            "塗りつぶした箇所がある間はルーペを使えません。");
        Translate("shot.selection.move", "Move", "Сдвинуть", "Verschieben", "Déplacer", "移动", "移動");
        Translate("shot.selection.resize", "Resize ↘", "Размер ↘", "Größe ↘", "Taille ↘", "大小 ↘", "サイズ ↘");
        Translate("shot.selection.left", "Left", "Влево", "Links", "Gauche", "向左", "左");
        Translate("shot.selection.up", "Up", "Вверх", "Oben", "Haut", "向上", "上");
        Translate("shot.selection.down", "Down", "Вниз", "Unten", "Bas", "向下", "下");
        Translate("shot.selection.right", "Right", "Вправо", "Rechts", "Droite", "向右", "右");
        Translate("shot.selection.size.pixels", "{0} × {1} px", "{0} × {1} пикс.", "{0} × {1} px",
            "{0} × {1} px", "{0} × {1} 像素", "{0} × {1} px");
        Translate("shot.selection.size.screenPixels", "{0} × {1} screen px", "{0} × {1} пикс. экрана", "{0} × {1} Bildschirm-Pixel",
            "{0} × {1} px écran", "{0} × {1} 屏幕像素", "{0} × {1} 画面ピクセル");
        Translate("shot.selection.size.points", "{0} × {1} pt", "{0} × {1} пт", "{0} × {1} pt",
            "{0} × {1} pts", "{0} × {1} 点", "{0} × {1} pt");
        Translate("shot.burst", "Burst", "Серия кадров", "Bildserie", "Rafale", "连拍", "連写");
        Translate("shot.burst.interrupted", "Burst interrupted", "Серия прервана", "Bildserie unterbrochen",
            "Rafale interrompue", "连拍已中断", "連写が中断されました");
        Translate("shot.burst.hint", "Capture this area for up to {0} s, then choose a frame",
            "Снимать область до {0} с, затем выбрать один кадр",
            "Bereich bis zu {0} s aufnehmen, dann ein Bild wählen", "Capturer la zone pendant {0} s maximum puis choisir une image",
            "连拍此区域最多 {0} 秒，然后选择一帧", "この範囲を最大 {0} 秒間連写してからフレームを選択");
        Translate("shot.burst.stop", "Stop and choose a frame", "Остановить и выбрать кадр",
            "Anhalten und Bild wählen", "Arrêter et choisir une image", "停止并选择画面", "停止してフレームを選択");
        Translate("shot.burst.lock", "Use the slider to pick a frame. Switch sources to resize the area.",
            "Листайте кадры стрелками или ползунком. Чтобы двигать рамку, нажмите «При сохранении».",
            "Bild am Regler wählen. Zum Ändern des Bereichs die Quelle wechseln.",
            "Choisissez une image avec le curseur. Changez de source pour redimensionner la zone.",
            "拖动滑块选择画面。切换来源后可调整区域。", "スライダーで画像を選択します。範囲の変更には取得方法を切り替えてください。");
        Translate("shot.burst.pick", "Choose a frame", "Выбрать кадр", "Bild wählen", "Choisir une image", "选择画面", "フレームを選択");
        Translate("shot.burst.prev", "Previous frame", "Предыдущий кадр", "Vorheriges Bild", "Image précédente", "上一帧", "前のフレーム");
        Translate("shot.burst.next", "Next frame", "Следующий кадр", "Nächstes Bild", "Image suivante", "下一帧", "次のフレーム");
        Translate("shot.burst.elapsed", "{0:0.0} s", "{0:0.0} с", "{0:0.0} s", "{0:0.0} s", "{0:0.0} 秒", "{0:0.0} 秒");
        Translate("shot.frame", "Frame", "Кадр", "Bild", "Image", "画面", "フレーム");
        Translate("shot.retry", "Frame unavailable. Pick again.", "Кадр недоступен. Выберите другой.", "Bild fehlt. Erneut wählen.",
            "Image indisponible. Réessayez.", "画面不可用，请重选。", "別のフレームを選択してください。");
        Translate("shot.atStart", "At shortcut", "При вызове", "Bei Aufruf", "Au raccourci", "快捷键时", "起動時");
        Translate("shot.atSave", "At confirmation", "При сохранении", "Beim Bestätigen", "À la validation", "确认时", "確定時");
        Translate("shot.freeze", "Freeze now", "Заморозить сейчас", "Jetzt einfrieren", "Figer maintenant", "立即冻结", "今すぐ固定");
        Translate("shot.still", "Frozen now", "Кадр зафиксирован", "Bild eingefroren", "Image figée", "已冻结", "固定済み");
        Translate("shot.wait", "Loading frame…", "Загружаем кадр…", "Bild wird geladen…", "Chargement…", "正在载入画面…", "読み込み中…");
        Translate("shot.options", "Recording options", "Параметры записи", "Aufnahmeoptionen",
            "Options d’enregistrement", "录制选项", "録画設定");
        Translate("shot.duration", "Time limit", "Длительность", "Zeitlimit", "Durée maximale", "时长上限", "最長時間");
        Translate("shot.gif", "GIF supports up to 256 colors per frame. Choose WebP for gradients.",
            "В GIF до 256 цветов на кадр. Для плавных переходов цвета выберите WebP.",
            "GIF nutzt bis zu 256 Farben pro Bild. Wählen Sie WebP für Farbverläufe.",
            "GIF utilise jusqu’à 256 couleurs par image. Pour les dégradés, choisissez WebP.",
            "GIF 每帧最多支持 256 种颜色。如需平滑渐变，请选择 WebP。",
            "GIF は各フレーム最大 256 色です。グラデーションには WebP が適しています。");
        Translate("shot.png", "PNG preserves every pixel. A good choice for text and diagrams.",
            "PNG сохраняет изображение без потерь. Подходит для текста и схем.",
            "PNG speichert verlustfrei und eignet sich für Text und Diagramme.",
            "Le PNG conserve chaque pixel. Idéal pour le texte et les schémas.",
            "PNG 无损保存每个像素，适合文字和图表。", "PNG は画質を落とさず保存できます。文字や図に適しています。");
        Translate("shot.record.start", "Record now", "Записать сразу", "Sofort starten",
            "Démarrer", "立即录制", "今すぐ録画");
        Translate("shot.record.prepare.start", "In {0} s", "Через {0} с", "In {0} s",
            "Dans {0} s", "{0} 秒后", "{0} 秒後");
        Translate("shot.record.prepare.action", "Start recording in {0} seconds", "Начать запись через {0} секунды",
            "Aufnahme in {0} Sekunden starten", "Démarrer l’enregistrement dans {0} secondes",
            "{0} 秒后开始录制", "{0} 秒後に録画を開始");
        Translate("shot.record.prepare.status", "Preparing", "Подготовка", "Vorbereitung", "Préparation", "准备中", "準備中");
        Translate("shot.export.once", "Format for this shot", "Формат этого снимка", "Format für dieses Bild",
            "Format de cette capture", "本次截图格式", "今回の保存形式");
        Translate("shot.export.as", "Save as…", "Сохранить как…", "Speichern unter…",
            "Enregistrer sous…", "另存为…", "名前を付けて保存…");
        Translate("shot.live", "Live screen", "Текущий экран", "Live-Bild", "Écran en direct", "实时画面", "現在の画面");
        Translate("shot.frozen", "Frozen frame", "Кадр при вызове", "Standbild", "Image figée", "已冻结画面", "固定した画面");
        Translate("shot.start", "Drag to select an area", "Выделите область мышью", "Bereich mit der Maus aufziehen",
            "Faites glisser pour sélectionner une zone", "拖动以选择区域", "ドラッグして範囲を選択");
        Translate("shot.full", "Full screen", "Весь экран", "Vollbild", "Plein écran", "全屏", "画面全体");
        Translate("shot.dismiss", "Cancel", "Отмена", "Abbrechen", "Annuler", "取消", "キャンセル");
        Translate("shot.crop", "Select", "Область", "Auswahl", "Zone", "选区", "範囲");
        Translate("shot.box", "Box", "Рамка", "Rechteck", "Cadre", "矩形", "四角形");
        Translate("shot.oval", "Oval", "Овал", "Oval", "Ovale", "椭圆", "楕円");
        Translate("shot.cover", "Redact", "Скрыть", "Schwärzen", "Masquer", "涂黑", "黒塗り");
        Translate("shot.count", "Number", "Номер", "Nummer", "Numéro", "编号", "番号");
        Translate("shot.highlight", "Highlight", "Маркер", "Marker", "Surligner", "荧光笔", "マーカー");
        Translate("shot.pen", "Pen", "Перо", "Stift", "Stylo", "画笔", "ペン");
        Translate("shot.image", "Copy image", "Копировать", "Bild kopieren", "Copier l’image", "复制图片", "画像をコピー");
        Translate("shot.text", "Copy text", "Копировать текст", "Text kopieren", "Copier le texte", "复制文字", "文字をコピー");
        Translate("shot.file", "Save", "Сохранить", "Speichern", "Enregistrer", "保存", "保存");
        Translate("shot.video", "Record", "Записать", "Aufnehmen", "Filmer", "录屏", "画面録画");
        Translate("shot.dragbar", "Move toolbar", "Переместить панель", "Leiste verschieben",
            "Déplacer la barre", "移动工具栏", "ツールバーを移動");
        Translate("shot.tip.freeze", "Capture the screen now and keep editing this frame.",
            "Снять экран сейчас и продолжить разметку на этом кадре.",
            "Den Bildschirm jetzt aufnehmen und dieses Bild weiter bearbeiten.",
            "Capturer l’écran maintenant et continuer à annoter cette image.",
            "立即截取屏幕并继续标注此画面。", "今の画面を撮影し、その画像に書き込みを続けます。");
        Translate("shot.tip.format", "Set the time limit. ClipboardPal remembers your last choice of WebP or GIF.",
            "Задайте длительность. ClipboardPal запомнит выбранный формат WebP или GIF.",
            "Zeitlimit festlegen. ClipboardPal merkt sich die Formatwahl zwischen WebP und GIF.",
            "Réglez la durée. ClipboardPal mémorise le dernier format choisi, WebP ou GIF.",
            "设置时长上限。ClipboardPal 会记住上次选择的 WebP 或 GIF 格式。",
            "録画時間を設定します。前回選んだ形式（WebP または GIF）が保存されます。");
        Translate("shot.tip.export", "Change the format or save this picture to a different folder.",
            "Изменить формат или сохранить этот снимок в другую папку.",
            "Format ändern oder dieses Bild in einem anderen Ordner speichern.",
            "Changer de format ou enregistrer cette image dans un autre dossier.",
            "更改格式或将此截图保存到其他文件夹。", "形式を変更したり、この画像を別のフォルダーに保存したりできます。");
        Translate("shot.tip.crop", "Drag the area or an edge. With the canvas focused, use arrows to move or Shift + arrows to resize.",
            "Перетаскивайте рамку или её край. Когда рабочая область в фокусе, стрелки двигают рамку, Shift + стрелки меняют размер.",
            "Bereich oder Rand ziehen. Bei Fokus auf der Fläche verschieben Pfeiltasten den Bereich, Umschalt + Pfeiltasten ändern die Größe.",
            "Faites glisser la zone ou un bord. Avec le focus sur la zone de travail, utilisez les flèches pour déplacer et Maj + flèches pour redimensionner.",
            "拖动选区或边缘。画布获得焦点时，使用方向键移动，按 Shift + 方向键调整大小。",
            "範囲または端をドラッグ。作業領域にフォーカスがあるときは、矢印キーで移動、Shift + 矢印キーでサイズ変更。");
        Translate("shot.tip.cover", "Drag over private details to cover them in black", "Обведите данные, чтобы закрыть их чёрным прямоугольником",
            "Über vertrauliche Stellen ziehen, um sie zu schwärzen", "Faites glisser pour masquer les données en noir",
            "拖动以用黑色遮盖隐私内容", "隠す部分をドラッグして黒く塗りつぶします");
        Translate("shot.tip.count", "Click to place number {0}", "Щёлкните, чтобы поставить номер {0}", "Klicken für Nummer {0}",
            "Cliquez pour placer le numéro {0}", "点击添加编号 {0}", "クリックして番号 {0} を配置");
        Translate("shot.tip.arrow", "Drag towards the target", "Протяните стрелку к цели", "Zum Pfeilziel ziehen",
            "Faites glisser vers la cible", "朝箭头方向拖动", "矢印の先端までドラッグ");
        Translate("shot.tip.draw", "Hold and draw freely", "Зажмите кнопку мыши и рисуйте", "Gedrückt halten und zeichnen",
            "Maintenez et dessinez à main levée", "按住并自由绘制", "押したまま自由に描画");
        Translate("shot.tip.box", "Drag from corner to corner", "Тяните от угла к углу", "Von Ecke zu Ecke ziehen",
            "Reliez deux coins opposés", "从一角拖到对角", "対角線上にドラッグ");
        Translate("shot.tip.oval", "Drag diagonally to circle a detail", "Тяните по диагонали вокруг детали", "Diagonal um ein Detail ziehen",
            "Encerclez un détail en diagonale", "沿对角线拖动圈出细节", "囲む部分を斜めにドラッグ");
        Translate("shot.tip.marker", "Drag across text to highlight it", "Проведите по тексту, чтобы выделить его", "Über den Text ziehen",
            "Glissez sur le texte à surligner", "拖过要突出显示的文字", "文字をなぞって強調");
        Translate("shot.tip.text", "Recognize and copy the text in the frame", "Распознать и скопировать текст внутри рамки",
            "Text im Rahmen erkennen und kopieren", "Reconnaître et copier le texte de la zone",
            "识别并复制选区内的文字", "範囲内の文字を認識してコピー");
        Translate("shot.tip.picture", "Copy the picture with your marks", "Скопировать снимок с разметкой",
            "Bild mit Markierungen kopieren", "Copier l’image annotée", "复制带标注的截图", "注釈を含む画像をコピー");
        Translate("shot.tip.record", "Live screen · Up to 5 fps · No audio",
            "Текущий экран · До 5 кадров/с · Без звука", "Live-Bild · Bis zu 5 Bilder/s · Ohne Ton",
            "Écran en direct · 5 i/s max. · Sans son", "实时屏幕 · 最高 5 帧/秒 · 无声", "現在の画面 · 最大 5 fps · 音声なし");
        Translate("shot.tip.esc", "Esc also saves recognized text in history", "Esc также сохранит распознанный текст в истории",
            "Esc speichert erkannten Text auch im Verlauf", "Échap ajoute aussi le texte reconnu à l’historique",
            "按 Esc 也会将识别的文字保存到历史记录", "Esc で認識した文字も履歴に保存");
        Translate("shot.tip.folder", "Save in the configured folder", "Сохранить в папку из настроек", "Im gewählten Ordner speichern",
            "Enregistrer dans le dossier configuré", "保存到设置的文件夹", "設定したフォルダーに保存");
        Translate("shot.record.length", "{0} s", "{0} с", "{0} s", "{0} s", "{0} 秒", "{0} 秒");
        Translate("shot.record", "Record this area live for {0} s · {1}. Press the capture shortcut again to stop.",
            "Записывать область экрана {0} с · {1}. Повторное нажатие сочетания для снимка остановит запись.",
            "Bereich {0} s live als {1} aufnehmen. Zum Beenden erneut das Screenshot-Kürzel drücken.",
            "Enregistrer cette zone en direct pendant {0} s · {1}. Réutilisez le raccourci de capture pour arrêter.",
            "实时录制此区域 {0} 秒 · {1}。再次按截图快捷键即可停止。",
            "この範囲を {0} 秒間ライブ録画します（{1}）。撮影ショートカットをもう一度押すと停止します。");
        Translate("shot.record.discard", "Discard recording", "Отменить запись", "Aufnahme verwerfen",
            "Abandonner l’enregistrement", "放弃录制", "録画を破棄");
        Translate("screenshot.error.desktopGeometry", "Cannot map this desktop. Try using one display.",
            "Не удалось определить границы рабочего стола. Попробуйте с одним экраном.",
            "Bildschirmgrenzen unbekannt. Verwenden Sie nur einen Bildschirm.",
            "Limites du bureau inconnues. Essayez avec un seul écran.",
            "无法确定桌面边界。请尝试只使用一台显示器。", "画面の範囲を特定できません。ディスプレイを1台にしてお試しください。");
        Translate("shot.record.cancelPreparation", "Cancel countdown", "Отменить отсчёт", "Countdown abbrechen",
            "Annuler le compte à rebours", "取消倒计时", "カウントダウンをキャンセル");
        Translate("shot.record.stop", "Stop and save", "Остановить и сохранить", "Anhalten und speichern",
            "Arrêter et enregistrer", "停止并保存", "停止して保存");
        Translate("shot.record.save", "Save animation", "Сохранить анимацию", "Animation speichern",
            "Enregistrer l’animation", "保存动画", "アニメーションを保存");
        Translate("shot.record.saved", "Animation saved", "Анимация сохранена", "Animation gespeichert",
            "Animation enregistrée", "动画已保存", "アニメーションを保存しました");
        Translate("shot.record.failed", "Couldn’t save the animation. Try a smaller area or check the folder.",
            "Не удалось сохранить анимацию. Уменьшите область или проверьте папку.",
            "Animation nicht gespeichert. Bereich verkleinern oder Ordner prüfen.",
            "Échec de l’enregistrement. Réduisez la zone ou vérifiez le dossier.",
            "无法保存动画。请缩小区域或检查文件夹。", "保存できません。範囲を小さくするかフォルダーを確認してください。");
        Translate("screenshot.saved.file", "Screenshot saved", "Снимок сохранён", "Screenshot gespeichert",
            "Capture enregistrée", "截图已保存", "スクリーンショットを保存しました");
        Translate("viewer.saved", "Image saved", "Изображение сохранено", "Bild gespeichert",
            "Image enregistrée", "图片已保存", "画像を保存しました");
        Translate("screenshot.error.file", "Couldn’t save. Check the folder and file extension.",
            "Не удалось сохранить. Проверьте папку и расширение файла.",
            "Speichern fehlgeschlagen. Ordner und Dateiendung prüfen.",
            "Échec de l’enregistrement. Vérifiez le dossier et l’extension.",
            "无法保存。请检查文件夹和扩展名。", "保存できません。フォルダーと拡張子を確認してください。");
    }
}
