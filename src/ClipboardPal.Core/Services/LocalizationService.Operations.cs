namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels for the allowlisted operation stages and outcomes.</summary>
    private static void AddOperationsTranslations()
    {
        Translate("diag.ui.window", "Last {0} checks · p95 {1} ms", "Последние {0} замеров · p95 {1} мс",
            "Letzte {0} Messungen · p95 {1} ms", "{0} dernières mesures · p95 {1} ms",
            "最近 {0} 次检测 · p95 {1} 毫秒", "直近 {0} 回の計測 · p95 {1} ミリ秒");
        Translate("diag.managed", "Managed heap ≈ {0:N1} MiB", "Управляемая куча ≈ {0:N1} МиБ",
            "Verwalteter Heap ≈ {0:N1} MiB", "Tas managé ≈ {0:N1} Mio", "托管堆 ≈ {0:N1} MiB", "マネージド ヒープ ≈ {0:N1} MiB");
        Translate(
            key: "diag.operations.title",
            english: "Recent operations",
            russian: "Недавние операции",
            german: "Letzte Vorgänge",
            french: "Opérations récentes",
            chinese: "近期操作",
            japanese: "最近の操作");
        Translate(
            key: "diag.operations.empty",
            english: "No operations recorded",
            russian: "Операций пока нет",
            german: "Keine Vorgänge erfasst",
            french: "Aucune opération enregistrée",
            chinese: "暂无操作记录",
            japanese: "操作の記録はありません");
        Translate(
            key: "diag.operations.item",
            english: "{0} · {1}: {2} ({3} ms)",
            russian: "{0} · {1}: {2} ({3} мс)",
            german: "{0} · {1}: {2} ({3} ms)",
            french: "{0} · {1} : {2} ({3} ms)",
            chinese: "{0} · {1}：{2}（{3} 毫秒）",
            japanese: "{0} · {1}：{2}（{3} ミリ秒）");

        Translate(
            key: "diag.stage.DesktopStartup",
            english: "App startup",
            russian: "Запуск приложения",
            german: "App-Start",
            french: "Démarrage de l’application",
            chinese: "应用启动",
            japanese: "アプリの起動");
        Translate(
            key: "diag.stage.DesktopDispatch",
            english: "Launcher command",
            russian: "Команда запуска",
            german: "Startbefehl",
            french: "Commande de lancement",
            chinese: "启动器命令",
            japanese: "起動コマンド");
        Translate(
            key: "diag.stage.CaptureInitialRead",
            english: "Read initial screen image",
            russian: "Получение исходного кадра",
            german: "Erstes Bildschirmbild erfassen",
            french: "Capture de l’image initiale",
            chinese: "读取初始屏幕画面",
            japanese: "初期画面の取得");
        Translate(
            key: "diag.stage.CaptureHostShown",
            english: "Capture editor opened",
            russian: "Открытие редактора снимка",
            german: "Aufnahmeeditor geöffnet",
            french: "Ouverture de l’éditeur de capture",
            chinese: "打开截图编辑器",
            japanese: "キャプチャ編集画面を開く");
        Translate(
            key: "diag.stage.PanelShow",
            english: "Show panel",
            russian: "Показ панели",
            german: "Panel anzeigen",
            french: "Affichage du panneau",
            chinese: "显示面板",
            japanese: "パネルの表示");
        Translate(
            key: "diag.stage.PanelHide",
            english: "Hide panel",
            russian: "Скрытие панели",
            german: "Panel ausblenden",
            french: "Masquage du panneau",
            chinese: "隐藏面板",
            japanese: "パネルの非表示");
        Translate(
            key: "diag.stage.PanelClose",
            english: "Close panel",
            russian: "Закрытие панели",
            german: "Panel schließen",
            french: "Fermeture du panneau",
            chinese: "关闭面板",
            japanese: "パネルを閉じる");
        Translate(
            key: "diag.stage.ClipWait",
            english: "Wait to copy or paste",
            russian: "Ожидание копирования или вставки",
            german: "Warten auf Kopieren oder Einfügen",
            french: "Attente de copie ou de collage",
            chinese: "等待复制或粘贴",
            japanese: "コピーまたは貼り付けの待機");
        Translate(
            key: "diag.stage.ClipClipboard",
            english: "Clipboard write",
            russian: "Запись в буфер",
            german: "In Zwischenablage schreiben",
            french: "Écriture dans le presse-papiers",
            chinese: "写入剪贴板",
            japanese: "クリップボードへの書き込み");
        Translate(
            key: "diag.stage.ClipFocus",
            english: "Paste into target",
            russian: "Вставка в выбранное окно",
            german: "Im Zielfenster einfügen",
            french: "Collage dans la fenêtre cible",
            chinese: "粘贴到目标窗口",
            japanese: "対象ウィンドウへの貼り付け");
        Translate(
            key: "diag.stage.ClipQueueCommit",
            english: "Queue update",
            russian: "Обновление очереди",
            german: "Warteschlange aktualisieren",
            french: "Mise à jour de la file",
            chinese: "更新队列",
            japanese: "キューの更新");
        Translate(
            key: "diag.stage.RegionLoad",
            english: "Open image for region selection",
            russian: "Открытие изображения для выбора области",
            german: "Bild zur Bereichsauswahl öffnen",
            french: "Ouverture de l’image pour la sélection",
            chinese: "打开图片以选择区域",
            japanese: "範囲選択用の画像を開く");
        Translate(
            key: "diag.stage.RegionRecognition",
            english: "Recognize text in region",
            russian: "Распознавание текста в области",
            german: "Text im Bereich erkennen",
            french: "Reconnaissance du texte dans la zone",
            chinese: "识别区域中的文字",
            japanese: "範囲内の文字認識");
        Translate(
            key: "diag.stage.OcrProbe",
            english: "Check OCR engines",
            russian: "Проверка движков OCR",
            german: "OCR-Engines prüfen",
            french: "Vérification des moteurs OCR",
            chinese: "检查文字识别引擎",
            japanese: "OCR エンジンの確認");
        Translate(
            key: "diag.stage.ShutdownHandoff",
            english: "Finish pending actions at exit",
            russian: "Завершение действий при выходе",
            german: "Laufende Aktionen beim Beenden abschließen",
            french: "Fin des actions en cours à la fermeture",
            chinese: "退出时完成待处理操作",
            japanese: "終了時に処理中の操作を完了");
        Translate(
            key: "diag.stage.ShutdownHistory",
            english: "Save history at exit",
            russian: "Сохранение истории при выходе",
            german: "Verlauf beim Beenden speichern",
            french: "Enregistrement de l’historique à la fermeture",
            chinese: "退出时保存历史记录",
            japanese: "終了時に履歴を保存");

        Translate(
            key: "diag.reason.Completed",
            english: "completed",
            russian: "завершено",
            german: "abgeschlossen",
            french: "terminé",
            chinese: "已完成",
            japanese: "完了");
        Translate(
            key: "diag.reason.Cancelled",
            english: "cancelled",
            russian: "отменено",
            german: "abgebrochen",
            french: "annulé",
            chinese: "已取消",
            japanese: "キャンセル");
        Translate(
            key: "diag.reason.TimedOut",
            english: "timed out",
            russian: "истекло время ожидания",
            german: "Zeitlimit erreicht",
            french: "délai dépassé",
            chinese: "等待超时",
            japanese: "タイムアウト");
        Translate(
            key: "diag.reason.Rejected",
            english: "declined",
            russian: "отклонено",
            german: "abgelehnt",
            french: "refusé",
            chinese: "已拒绝",
            japanese: "拒否");
        Translate(
            key: "diag.reason.Failed",
            english: "failed",
            russian: "ошибка",
            german: "fehlgeschlagen",
            french: "échec",
            chinese: "失败",
            japanese: "失敗");
        Translate(
            key: "diag.reason.Busy",
            english: "app busy",
            russian: "приложение занято",
            german: "App beschäftigt",
            french: "application occupée",
            chinese: "应用正忙",
            japanese: "アプリが処理中");
        Translate(
            key: "diag.reason.ManualPaste",
            english: "manual paste required",
            russian: "нужна ручная вставка",
            german: "manuell einfügen",
            french: "collage manuel requis",
            chinese: "需要手动粘贴",
            japanese: "手動で貼り付け");
        Translate(
            key: "diag.reason.Background",
            english: "running in background",
            russian: "работает в фоне",
            german: "läuft im Hintergrund",
            french: "en arrière-plan",
            chinese: "在后台运行",
            japanese: "バックグラウンドで実行中");
        Translate(
            key: "diag.reason.Hotkey",
            english: "keyboard shortcut",
            russian: "сочетание клавиш",
            german: "Tastenkürzel",
            french: "raccourci clavier",
            chinese: "键盘快捷键",
            japanese: "キーボードショートカット");
        Translate(
            key: "diag.reason.Tray",
            english: "tray icon or menu",
            russian: "значок или меню в трее",
            german: "Infobereichssymbol oder -menü",
            french: "icône ou menu système",
            chinese: "托盘图标或菜单",
            japanese: "トレイのアイコンまたはメニュー");
        Translate(
            key: "diag.reason.Terminal",
            english: "launch command",
            russian: "команда запуска",
            german: "Startbefehl",
            french: "commande de lancement",
            chinese: "启动命令",
            japanese: "起動コマンド");
        Translate(
            key: "diag.reason.DesktopEdge",
            english: "screen corner",
            russian: "угол экрана",
            german: "Bildschirmecke",
            french: "coin de l’écran",
            chinese: "屏幕角落",
            japanese: "画面の隅");
        Translate(
            key: "diag.reason.Dismissed",
            english: "dismissed",
            russian: "панель убрана",
            german: "ausgeblendet",
            french: "panneau masqué",
            chinese: "面板已收起",
            japanese: "パネルを非表示");
        Translate(
            key: "diag.reason.FocusLost",
            english: "focus left the panel",
            russian: "фокус ушёл из панели",
            german: "Panel hat den Fokus verloren",
            french: "perte du focus du panneau",
            chinese: "面板失去焦点",
            japanese: "パネルからフォーカスが移動");
        Translate(
            key: "diag.reason.OutsideClick",
            english: "clicked outside",
            russian: "клик вне панели",
            german: "außerhalb geklickt",
            french: "clic en dehors du panneau",
            chinese: "点击了面板外部",
            japanese: "パネル外をクリック");
        Translate(
            key: "diag.reason.Handoff",
            english: "copy or paste",
            russian: "копирование или вставка",
            german: "Kopieren oder Einfügen",
            french: "copie ou collage",
            chinese: "复制或粘贴",
            japanese: "コピーまたは貼り付け");
        Translate(
            key: "diag.reason.Stopping",
            english: "app is shutting down",
            russian: "приложение завершает работу",
            german: "App wird beendet",
            french: "fermeture de l’application",
            chinese: "应用正在退出",
            japanese: "アプリの終了中");
    }
}
