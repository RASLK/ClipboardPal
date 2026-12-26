namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Adds settings captions and option labels to every supported language.</summary>
    static partial void AddSettingsTranslations()
    {
        Translate("row.highlightMatches", "Highlight matches", "Подсветка совпадений",
            "Treffer hervorheben", "Surligner les résultats", "高亮显示匹配项", "一致箇所を強調表示");
        Translate("hint.highlightMatches",
            "Mark matching text in cards, rows and the preview.",
            "Выделять найденный текст в карточках, строках и предпросмотре.",
            "Gefundenen Text in Karten, Zeilen und in der Vorschau markieren.",
            "Surligner le texte trouvé dans les cartes, les lignes et l’aperçu.",
            "在卡片、列表行和预览中突出显示匹配的文本。", "カード、行、プレビューで一致したテキストを強調表示します。");
        Translate("row.suggestCorrections", "Suggest typo corrections", "Подсказки при опечатках",
            "Suchkorrekturen vorschlagen", "Suggérer une correction", "搜索纠错建议", "検索語の修正を提案");
        Translate("hint.suggestCorrections",
            "If a word of 4–32 letters has no match, suggest a local correction from this view. Select it to search again.",
            "Если слово из 4–32 букв не найдено, предложить исправление из текущего раздела. Нажмите на подсказку для нового поиска.",
            "Bei einem Wort mit 4–32 Buchstaben ohne Treffer eine Korrektur aus der aktuellen Ansicht anbieten. Zum Suchen auswählen.",
            "Pour un mot de 4 à 32 lettres sans résultat, proposer une correction issue de la vue actuelle. Sélectionnez-la pour relancer la recherche.",
            "如果 4–32 个字母的词没有匹配项，从当前视图提供纠错建议。选择建议即可重新搜索。",
            "4～32 文字の単語が見つからない場合に現在の表示から修正候補を提案します。候補を選ぶと再検索します。");
        Translate("panel.suggestCorrection", "Search for “{0}”?", "Искать «{0}»?",
            "Nach „{0}“ suchen?", "Rechercher « {0} » ?", "搜索“{0}”？", "「{0}」で検索しますか？");
        Translate("hotkey.unsupported",
            "This shortcut is unavailable on this device. Record a new shortcut with a modifier.",
            "Это сочетание недоступно на устройстве. Задайте другое с клавишей-модификатором.",
            "Diese Tastenkombination ist hier nicht verfügbar. Wählen Sie eine neue mit einer Zusatztaste.",
            "Ce raccourci est indisponible sur cet appareil. Choisissez-en un autre avec une touche de modification.",
            "此设备不支持该快捷键。请设置包含修饰键的新快捷键。",
            "このデバイスでは使用できません。修飾キーを含む新しいショートカットを設定してください。");
        Translate("settings.unavailable", "Settings unavailable", "Настройки недоступны",
            "Einstellungen nicht verfügbar", "Réglages indisponibles", "设置不可用", "設定を読み込めません");
        Translate("settings.unavailable.help",
            "ClipboardPal could not read settings.json. Clipboard monitoring is off. Your history and settings are unchanged. Check the file, permissions and app version, then restart ClipboardPal.",
            "Не удалось прочитать settings.json. Отслеживание буфера выключено. История и настройки сохранены без изменений. Проверьте файл, права доступа и версию приложения, затем перезапустите ClipboardPal.",
            "ClipboardPal kann settings.json nicht lesen. Die Überwachung der Zwischenablage ist aus. Verlauf und Einstellungen bleiben unverändert. Prüfen Sie Datei, Berechtigungen und App-Version und starten Sie ClipboardPal neu.",
            "Lecture de settings.json impossible. Le suivi du presse-papiers est désactivé. L’historique et les réglages sont intacts. Vérifiez le fichier, les autorisations et la version de l’application, puis relancez ClipboardPal.",
            "无法读取 settings.json。剪贴板监控已关闭。历史记录和设置未更改。请检查文件、访问权限和应用版本，然后重新启动 ClipboardPal。",
            "settings.json を読み込めないためクリップボードの監視を停止しました。履歴と設定は変更されていません。ファイル、アクセス権、アプリのバージョンを確認してから、ClipboardPal を再起動してください。");
        Translate("settings.tab.general", "General", "Основные", "Allgemein", "Général", "常规", "一般");
        Translate("settings.tab.capture", "Screenshots & recording", "Снимки и запись", "Screenshots & Aufnahme",
            "Captures et enregistrement", "截图和录制", "スクリーンショットと録画");
        Translate("settings.tab.appearance", "Appearance", "Внешний вид", "Darstellung", "Apparence", "外观", "外観");
        Translate("settings.tab.panel", "Panel", "Панель", "Panel", "Panneau", "面板", "パネル");
        Translate("settings.tab.behavior", "Copy & paste", "Копирование и вставка", "Kopieren & Einfügen",
            "Copier-coller", "复制和粘贴", "コピーと貼り付け");
        Translate("settings.tab.ocr", "Text recognition", "Распознавание текста", "Texterkennung",
            "Reconnaissance du texte", "文字识别", "文字認識");
        Translate("settings.tab.history", "History & privacy", "История и приватность", "Verlauf & Datenschutz",
            "Historique et confidentialité", "历史记录和隐私", "履歴とプライバシー");
        Translate("settings.storage.title", "Local storage usage", "Объём локального хранилища", "Lokaler Speicherbedarf",
            "Espace de stockage local utilisé", "本地存储用量", "ローカルストレージの使用量");
        Translate("settings.storage.measure", "Measure storage", "Измерить объём", "Speicherbedarf ermitteln",
            "Mesurer l’espace utilisé", "测量存储用量", "使用量を計測");
        Translate("settings.storage.measuring", "Measuring…", "Измеряем…", "Speicherbedarf wird ermittelt…",
            "Mesure en cours…", "正在测量…", "計測中…");
        Translate("settings.storage.timeout", "Measurement timed out.", "Время измерения истекло.", "Zeitlimit für die Messung erreicht.",
            "Délai de mesure dépassé.", "测量超时。", "計測がタイムアウトしました。");
        Translate("settings.storage.waiting", "Measurement timed out. The file system has yet to respond.",
            "Время измерения истекло. Файловая система ещё не ответила.",
            "Zeitlimit für die Messung erreicht. Das Dateisystem hat noch nicht geantwortet.",
            "Délai de mesure dépassé. Le système de fichiers n’a pas encore répondu.",
            "测量超时。文件系统尚未响应。", "計測がタイムアウトしました。ファイルシステムからの応答がありません。");
        Translate("settings.storage.history", "History file", "Файл истории", "Verlaufsdatei",
            "Fichier d’historique", "历史记录文件", "履歴ファイル");
        Translate("settings.storage.images", "Saved PNG files", "Сохранённые PNG", "Gespeicherte PNG-Dateien",
            "Fichiers PNG enregistrés", "已保存的 PNG 文件", "保存済み PNG ファイル");
        Translate("settings.storage.recovery", "Recovery copy", "Копия для восстановления", "Wiederherstellungskopie",
            "Copie de récupération", "恢复副本", "復元用コピー");
        Translate("settings.storage.archives", "History archives", "Архивы истории", "Verlaufsarchive",
            "Archives de l’historique", "历史记录归档", "履歴アーカイブ");
        Translate("settings.storage.unavailable.images", "Image entries unavailable on load", "Записи изображений, недоступные при загрузке",
            "Beim Laden nicht verfügbare Bildeinträge", "Entrées d’images indisponibles au chargement",
            "加载历史记录时不可用的图片条目", "履歴の読み込み時に利用できなかった画像項目");
        Translate("settings.storage.unavailable", "Unavailable", "Нет данных", "Nicht verfügbar",
            "Indisponible", "不可用", "取得できません");
        Translate("settings.storage.bytes", "{0} B", "{0} Б", "{0} B", "{0} o", "{0} 字节", "{0} バイト");
        Translate("diag.history.title", "History storage", "Хранение истории", "Verlaufsspeicher", "Stockage de l’historique",
            "历史记录存储", "履歴の保存");
        Translate("diag.history.notLoaded", "History has yet to load.", "История ещё не загружена.", "Der Verlauf ist noch nicht geladen.",
            "L’historique reste à charger.", "历史记录尚未加载。", "履歴はまだ読み込まれていません。");
        Translate("diag.history.ready", "History loaded.", "История загружена.", "Der Verlauf wurde geladen.",
            "L’historique est chargé.", "历史记录已加载。", "履歴を読み込みました。");
        Translate("diag.history.recoveryPreview", "Showing the recovery copy. Saving is paused.",
            "Открыта копия для восстановления. Сохранение приостановлено.",
            "Die Wiederherstellungskopie wird angezeigt. Das Speichern ist pausiert.",
            "La copie de récupération est affichée. L’enregistrement est suspendu.",
            "正在显示恢复副本。保存已暂停。", "復元用コピーを表示しています。保存は一時停止中です。");
        Translate("diag.history.loadFailed", "History could not be loaded. Saving is paused.",
            "Не удалось загрузить историю. Сохранение приостановлено.",
            "Der Verlauf konnte nicht geladen werden. Das Speichern ist pausiert.",
            "Impossible de charger l’historique. L’enregistrement est suspendu.",
            "无法加载历史记录。保存已暂停。", "履歴を読み込めませんでした。保存は一時停止中です。");
        Translate("diag.history.saved", "History saved.", "История сохранена.", "Der Verlauf wurde gespeichert.",
            "L’historique est enregistré.", "历史记录已保存。", "履歴を保存しました。");
        Translate("diag.history.cleaningUp", "History saved. Cleaning up image files.", "История сохранена. Идёт очистка изображений.",
            "Der Verlauf wurde gespeichert. Bilddateien werden bereinigt.", "L’historique est enregistré. Nettoyage des images en cours.",
            "历史记录已保存。正在清理图片文件。", "履歴を保存しました。画像ファイルを整理しています。");
        Translate("diag.history.cleanupPending", "History saved. Image cleanup is incomplete.", "История сохранена. Очистка изображений не завершена.",
            "Der Verlauf wurde gespeichert. Die Bereinigung der Bilddateien ist unvollständig.",
            "L’historique est enregistré. Le nettoyage des images est incomplet.",
            "历史记录已保存。图片清理尚未完成。", "履歴を保存しました。画像ファイルの整理は完了していません。");
        Translate("diag.history.writeFailed", "History save failed.", "Не удалось сохранить историю.", "Der Verlauf konnte nicht gespeichert werden.",
            "Impossible d’enregistrer l’historique.", "无法保存历史记录。", "履歴を保存できませんでした。");
        Translate("diag.history.lastSave", "Last successful save {0} ago", "Последнее успешное сохранение {0} назад",
            "Letzte erfolgreiche Speicherung vor {0}", "Dernier enregistrement réussi il y a {0}",
            "上次成功保存于 {0} 前", "最後に正常に保存したのは {0} 前です");
        Translate("diag.history.noSave", "No successful save this session.", "В этой сессии ещё не было успешного сохранения.",
            "In dieser Sitzung wurde noch nicht erfolgreich gespeichert.", "Aucun enregistrement réussi dans cette session.",
            "本次会话中尚无成功保存。", "このセッションではまだ正常に保存されていません。");
        Translate("settings.tab.permissions", "Permissions", "Разрешения", "Berechtigungen",
            "Autorisations", "权限", "権限");
        Translate("settings.search", "Search all settings…", "Поиск по всем настройкам…", "Alle Einstellungen durchsuchen…",
            "Rechercher dans les réglages…", "搜索所有设置…", "すべての設定を検索…");
        Translate("settings.search.empty", "No settings found. Try a different search.", "Ничего не найдено. Измените запрос.",
            "Keine Einstellungen gefunden. Ändern Sie den Suchbegriff.", "Aucun réglage trouvé. Essayez une autre recherche.",
            "没有找到设置，请更换搜索词。", "設定が見つかりません。検索語を変えてください。");
        Translate("sec.ocr", "Text recognition", "Распознавание текста", "Texterkennung",
            "Reconnaissance du texte", "文字识别", "文字認識");
        Translate("hint.ocr", "Text in copied images is searchable. Use the OCR badge on an image to read a selected area.",
            "Текст на скопированных изображениях доступен в поиске. Чтобы распознать область, нажмите OCR на карточке.",
            "Text aus kopierten Bildern ist durchsuchbar. Mit OCR auf einer Bildkarte können Sie einen Bereich auslesen.",
            "Le texte des images copiées est accessible via la recherche. Utilisez OCR sur une image pour lire une zone.",
            "可以搜索已复制图片中的文字。点击图片上的 OCR 可识别其中一个区域。", "コピーした画像内の文字を検索できます。画像の OCR バッジを使うと、指定した範囲の文字を認識できます。");
        Translate("hint.ocr.engines", "Recognition runs offline on supported systems. The system engine uses the languages installed in the OS.",
            "На поддерживаемых системах распознавание работает офлайн. Системный движок использует языки, установленные в ОС.",
            "Auf unterstützten Systemen läuft die Erkennung offline. Die System-Engine verwendet die im Betriebssystem installierten Sprachen.",
            "La reconnaissance fonctionne hors ligne sur les systèmes compatibles. Le moteur système utilise les langues installées dans le système.",
            "在支持的系统上可离线识别。系统识别引擎使用操作系统中已安装的语言。", "対応システムではオフラインで認識します。システムの認識エンジンは OS にインストール済みの言語を使用します。");
        Translate("ocr.engines.title", "Recognition engines", "Движки распознавания", "Erkennungs-Engines", "Moteurs de reconnaissance", "识别引擎", "認識エンジン");
        Translate("ocr.engines.check", "Check engines", "Проверить движки", "Engines prüfen", "Vérifier les moteurs", "检查引擎", "エンジンを確認");
        Translate("ocr.engines.checking", "Checking…", "Проверка…", "Wird geprüft…", "Vérification…", "正在检查…", "確認中…");

        Translate("sec.screenshot", "Screenshots", "Снимки экрана", "Screenshots", "Captures d’écran", "屏幕截图", "スクリーンショット");
        Translate("settings.capture.timing", "When to capture the screenshot", "Момент снимка", "Zeitpunkt des Screenshots",
            "Moment de la capture", "截图时机", "スクリーンショットの撮影タイミング");
        Translate("settings.capture.live", "Current frame", "Текущий кадр", "Aktuelles Bild", "Image actuelle", "当前画面", "現在の画面");
        Translate("settings.capture.live.hint", "Uses the frame when you select Save, Copy, or press Esc.",
            "Кадр берётся при сохранении, копировании или нажатии Esc.",
            "Verwendet das Bild beim Speichern, Kopieren oder Drücken von Esc.",
            "Utilise l’image au moment d’enregistrer, de copier ou d’appuyer sur Échap.",
            "选择保存、复制或按下 Esc 时截取当时的画面。", "保存、コピー、Esc キーのいずれかで確定した瞬間の画面を撮影します。");
        Translate("settings.capture.frozen", "Frame at the shortcut", "Кадр на момент горячей клавиши",
            "Bild beim Drücken des Tastenkürzels", "Image au moment du raccourci", "按下快捷键时的画面", "ショートカットを押した時点の画面");
        Translate("settings.capture.frozen.hint", "Freeze the screen at the shortcut, then select an area in that frame.",
            "Зафиксировать экран по горячей клавише, затем выбрать область на этом кадре.",
            "Den Bildschirm beim Drücken des Kürzels einfrieren und danach einen Bereich auswählen.",
            "Figer l’écran au raccourci, puis sélectionner une zone dans cette image.",
            "按下快捷键时冻结画面，再从中选择区域。", "ショートカットを押した時点の画面を固定し、その後で範囲を選びます。");
        Translate("settings.capture.export", "File export", "Сохранение файлов", "Dateiexport",
            "Exportation", "导出文件", "ファイルの書き出し");
        Translate("settings.capture.png", "Lossless", "Без потерь", "Verlustfrei", "Sans perte", "无损", "可逆圧縮");
        Translate("settings.capture.jpeg", "For photos", "Для фото", "Für Fotos", "Pour les photos", "适合照片", "写真向け");
        Translate("settings.capture.webp", "For the web", "Для веба", "Fürs Web", "Pour le web", "适合网页", "ウェブ向け");
        Translate("settings.capture.mp4.config", "For MP4 set CLIPBOARDPAL_FFMPEG to the full path of a local FFmpeg with libx264.",
            "Для MP4 укажите в CLIPBOARDPAL_FFMPEG полный путь к локальному FFmpeg с libx264.",
            "Für MP4 setzen Sie CLIPBOARDPAL_FFMPEG auf den vollständigen Pfad zu FFmpeg mit libx264.",
            "Pour le MP4, indiquez dans CLIPBOARDPAL_FFMPEG le chemin complet de FFmpeg avec libx264.",
            "要使用 MP4，请将 CLIPBOARDPAL_FFMPEG 设为支持 libx264 的本地 FFmpeg 完整路径。",
            "MP4 には libx264 対応のローカル FFmpeg のフルパスを CLIPBOARDPAL_FFMPEG に指定してください。");
        Translate("settings.capture.mp4.quality.png", "Applies to MP4 recordings. PNG is lossless.",
            "Влияет на MP4. Снимки PNG сохраняются без потерь.",
            "Gilt für MP4-Aufnahmen. PNG ist verlustfrei.", "S’applique aux vidéos MP4. Le PNG est sans perte.",
            "适用于 MP4 录制。PNG 为无损格式。", "MP4 録画に適用します。PNG は可逆圧縮です。");
        Translate("settings.capture.mp4.quality.webp", "WebP stills are lossless at 100%. MP4 uses lossy compression.",
            "При 100% снимки WebP сохраняются без потерь. MP4 использует сжатие с потерями.",
            "WebP-Bilder sind bei 100 % verlustfrei. MP4 wird verlustbehaftet komprimiert.",
            "Les images WebP sont sans perte à 100 %. Le MP4 utilise une compression avec perte.",
            "质量为 100% 时 WebP 图片无损。MP4 使用有损压缩。", "WebP 静止画は 100% で可逆圧縮です。MP4 は非可逆圧縮です。");
        Translate("settings.capture.quality.png", "Applies to WebP recordings. PNG is lossless.",
            "Действует для записей WebP. Снимки PNG сохраняются без потерь.",
            "Gilt für WebP-Aufnahmen. PNG-Screenshots sind verlustfrei.",
            "S’applique aux enregistrements WebP. Les captures PNG sont sans perte.",
            "适用于 WebP 录制。PNG 截图为无损格式。", "WebP 録画に適用されます。PNG のスクリーンショットは可逆圧縮です。");
        Translate("settings.capture.quality.png.gif", "PNG is lossless. GIF has no quality setting.",
            "PNG сохраняется без потерь. У GIF нет настройки качества.",
            "PNG ist verlustfrei. GIF hat keine Qualitätseinstellung.",
            "Le PNG est sans perte. La qualité du GIF ne se règle pas.",
            "PNG 为无损格式。GIF 没有画质设置。", "PNG は可逆圧縮です。GIF に画質設定はありません。");
        Translate("settings.capture.quality.jpeg.gif", "Applies to JPEG screenshots. GIF has no quality setting.",
            "Действует для снимков JPEG. У GIF нет настройки качества.",
            "Gilt für JPEG-Screenshots. GIF hat keine Qualitätseinstellung.",
            "S’applique aux captures JPEG. La qualité du GIF ne se règle pas.",
            "适用于 JPEG 截图。GIF 没有画质设置。", "JPEG のスクリーンショットに適用されます。GIF に画質設定はありません。");
        Translate("settings.capture.quality.webp.gif", "WebP screenshots are lossless at 100%. GIF has no quality setting.",
            "Снимки WebP при 100% сохраняются без потерь. У GIF нет настройки качества.",
            "WebP-Screenshots sind bei 100 % verlustfrei. GIF hat keine Qualitätseinstellung.",
            "Les captures WebP à 100 % sont sans perte. La qualité du GIF ne se règle pas.",
            "WebP 截图在质量为 100% 时无损。GIF 没有画质设置。", "WebP のスクリーンショットは 100% で可逆圧縮になります。GIF に画質設定はありません。");
        Translate("settings.capture.quality.jpeg", "Applies to JPEG screenshots and recordings.",
            "Действует для снимков JPEG и записей.", "Gilt für JPEG-Screenshots und Aufnahmen.",
            "S’applique aux captures JPEG et aux enregistrements.", "适用于 JPEG 截图和录制。", "JPEG のスクリーンショットと録画に適用されます。");
        Translate("settings.capture.quality.webp", "Applies to screenshots and recordings. WebP at 100% is lossless.",
            "Действует для снимков и записей. При 100% WebP сохраняется без потерь.",
            "Gilt für Screenshots und Aufnahmen. WebP ist bei 100 % verlustfrei.",
            "S’applique aux captures et aux enregistrements. Le WebP à 100 % est sans perte.",
            "适用于截图和录制。WebP 质量为 100% 时无损。", "スクリーンショットと録画に適用されます。WebP は 100% で可逆圧縮になります。");
        Translate("settings.capture.format", "Screenshot file format", "Формат файла снимка", "Dateiformat für Screenshots",
            "Format de fichier de la capture", "截图文件格式", "スクリーンショットのファイル形式");
        Translate("settings.capture.quality", "Image quality", "Качество изображения", "Bildqualität", "Qualité d’image", "图像质量", "画質");
        Translate("settings.capture.quality.hint", "Applies to JPEG, WebP, and recordings. PNG is always lossless.",
            "Для JPEG, WebP и записи. PNG всегда сохраняется без потерь.",
            "Gilt für JPEG, WebP und Aufnahmen. PNG ist immer verlustfrei.",
            "Pour le JPEG, le WebP et les enregistrements. Le PNG est toujours sans perte.",
            "适用于 JPEG、WebP 和录制。PNG 始终为无损格式。", "JPEG、WebP、録画に適用されます。PNG は常に可逆圧縮です。");
        Translate("settings.capture.recording", "Recording · no audio", "Запись · без звука",
            "Aufnahme · ohne Ton", "Enregistrement · sans son", "录制 · 无声", "録画 · 音声なし");
        Translate("settings.capture.recording.format", "Recording format", "Формат записи", "Aufnahmeformat",
            "Format d’enregistrement", "录制格式", "録画形式");
        Translate("settings.capture.duration", "Maximum recording duration", "Максимум записи",
            "Maximale Aufnahmedauer", "Durée maximale d’enregistrement", "最长录制时长", "最長録画時間");
        Translate("settings.capture.duration.value", "{0} s", "{0} с", "{0} s", "{0} s", "{0} 秒", "{0} 秒");
        Translate("settings.capture.recording.hint", "Press the screenshot shortcut again to stop and save.",
            "Повторите сочетание клавиш снимка, чтобы остановить и сохранить запись.",
            "Drücken Sie das Screenshot-Kürzel erneut, um die Aufnahme vorzeitig zu beenden und zu speichern.",
            "Appuyez à nouveau sur le raccourci de capture pour arrêter et enregistrer sans attendre.",
            "再次按下截图快捷键可提前结束录制并保存。", "スクリーンショットのショートカットをもう一度押すと、録画を早めに終了して保存します。");
        Translate("settings.capture.destination", "Save location", "Куда сохранять", "Speicherort",
            "Emplacement d’enregistrement", "保存位置", "保存先");
        Translate("settings.capture.destination.hint", "For screenshots and recordings.", "Для снимков и записей.",
            "Für Screenshots und Aufnahmen.", "Pour les captures et les enregistrements.",
            "适用于截图和录制。", "スクリーンショットと録画に適用されます。");
        Translate("settings.capture.folder.default", "Choose a folder on first save", "Выбрать при первом сохранении",
            "Beim ersten Speichern auswählen", "Choisir au premier enregistrement", "首次保存时选择文件夹", "初回保存時にフォルダーを選択");
        Translate("settings.capture.folder.remember", "Remember folder", "Запомнить папку",
            "Ordner merken", "Mémoriser le dossier", "记住所选文件夹", "フォルダーを記憶");
        Translate("settings.capture.folder.browse", "Folder…", "Папка…", "Ordner…", "Dossier…", "文件夹…", "フォルダー…");
        Translate("settings.capture.folder.ask", "Ask where to save", "Спрашивать при сохранении", "Beim Speichern nachfragen",
            "Demander où enregistrer", "保存时询问", "保存時に選択");
        Translate("settings.capture.folder.choose", "Choose folder…", "Выбрать папку…", "Ordner auswählen…",
            "Choisir un dossier…", "选择文件夹…", "フォルダーを選択…");
        Translate("settings.capture.folder.clear", "Ask every time", "Спрашивать каждый раз", "Jedes Mal nachfragen",
            "Demander à chaque fois", "每次询问", "毎回確認する");
        Translate("settings.capture.folder.error", "Couldn’t select a folder on this device. Choose a local folder or ask when saving.",
            "Не удалось выбрать папку. Выберите локальную папку или оставьте запрос при сохранении.",
            "Der Ordner konnte nicht ausgewählt werden. Wählen Sie einen lokalen Ordner oder lassen Sie beim Speichern nachfragen.",
            "Impossible de sélectionner ce dossier. Choisissez un dossier local ou demandez à chaque enregistrement.",
            "无法选择此文件夹。请选择本地文件夹，或在保存时询问。", "フォルダーを選択できませんでした。ローカルフォルダーを選ぶか、保存時に指定してください。");
        Translate("settings.capture.controls", "Screenshot controls", "Управление снимками", "Screenshot-Bedienung",
            "Commandes de capture", "截图操作", "スクリーンショットの操作");
        Translate("row.screenshotHotkey.enabled", "Enable the screenshot shortcut", "Включить горячую клавишу снимка",
            "Screenshot-Kürzel aktivieren", "Activer le raccourci de capture", "启用截图快捷键", "撮影ショートカットを有効にする");
        Translate("row.screenshotHotkey", "Screenshot shortcut", "Горячая клавиша снимка", "Tastenkürzel für Screenshots",
            "Raccourci de capture", "截图快捷键", "撮影ショートカット");
        Translate("hint.screenshotHotkey", "Click the field, then press a new shortcut. Esc cancels.",
            "Нажмите на поле, затем введите новое сочетание. Esc отменяет назначение.",
            "Klicken Sie ins Feld und drücken Sie das neue Kürzel. Esc bricht ab.",
            "Cliquez dans le champ et appuyez sur le nouveau raccourci. Échap annule.",
            "点击输入框，然后按下新的快捷键。按 Esc 取消。", "欄をクリックして新しいキーを押します。Esc でキャンセルします。");
        Translate("row.screenshotEscSavesOcr", "When saving with Esc, keep recognized text in history",
            "При сохранении по Esc добавлять распознанный текст в историю",
            "Beim Speichern mit Esc erkannten Text im Verlauf behalten",
            "À l’enregistrement avec Échap, conserver le texte reconnu dans l’historique",
            "按 Esc 保存时将识别出的文字保留在历史记录中", "Esc で保存するとき、認識した文字を履歴にも保存");

        Translate("settings.appearance.cards", "Panel cards", "Карточки панели", "Karten im Panel",
            "Cartes du panneau", "面板卡片", "パネルのカード");
        Translate("settings.excluded.count", "Apps recognized: {0}", "Распознано приложений: {0}", "Erkannte Apps: {0}",
            "Applications reconnues : {0}", "已识别的应用：{0}", "認識されたアプリ：{0}");
        Translate("theme.newYear", "New Year", "Новогодняя", "Neujahr", "Nouvel an", "新年", "新年");
        Translate("theme.dusk", "Dusk", "Сумерки", "Abenddämmerung", "Crépuscule", "暮色", "夕暮れ");
        Translate("theme.graphite", "Graphite", "Графит", "Graphit", "Graphite", "石墨", "グラファイト");
        Translate("theme.nordic", "Nordic", "Север", "Nordisch", "Nordique", "北欧", "北欧");
        Translate("theme.aurora", "Aurora", "Сияние", "Polarlicht", "Aurore", "极光", "オーロラ");
        Translate("theme.forest", "Forest", "Лес", "Wald", "Forêt", "森林", "森");
        Translate("theme.paper", "Paper", "Бумага", "Papier", "Papier", "纸张", "紙");
        Translate("theme.midnight", "Midnight", "Полночь", "Mitternacht", "Minuit", "午夜", "真夜中");
        Translate("theme.autumn", "Autumn", "Осень", "Herbst", "Automne", "秋日", "秋");
        Translate("theme.preview", "Theme preview", "Предпросмотр темы", "Designvorschau",
            "Aperçu du thème", "主题预览", "テーマのプレビュー");
        Translate("theme.preview.effect", "Preview save", "Эффект сохранения", "Speichereffekt", "Effet de sauvegarde",
            "预览保存效果", "保存演出を確認");
    }
}
