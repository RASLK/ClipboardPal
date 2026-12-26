namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels for the allowlisted operation stages and outcomes.</summary>
    private static void AddOperationsTranslations()
    {
        Translate("diag.operations.title", "Recent operations", "Недавние операции", "Letzte Vorgänge",
            "Opérations récentes", "近期操作", "最近の操作");
        Translate("diag.operations.empty", "No operations recorded", "Операций пока нет", "Keine Vorgänge erfasst",
            "Aucune opération enregistrée", "暂无操作记录", "操作の記録はありません");
        Translate("diag.operations.item", "{0} · {1}: {2} ({3} ms)", "{0} · {1}: {2} ({3} мс)",
            "{0} · {1}: {2} ({3} ms)", "{0} · {1} : {2} ({3} ms)", "{0} · {1}：{2}（{3} 毫秒）", "{0} · {1}：{2}（{3} ミリ秒）");

        Translate("diag.stage.DesktopStartup", "App startup", "Запуск приложения", "App-Start", "Démarrage de l’application", "应用启动", "アプリの起動");
        Translate("diag.stage.DesktopDispatch", "Launcher command", "Команда запуска", "Startbefehl", "Commande de lancement", "启动器命令", "起動コマンド");
        Translate("diag.stage.PanelShow", "Show panel", "Показ панели", "Panel anzeigen", "Affichage du panneau", "显示面板", "パネルの表示");
        Translate("diag.stage.PanelHide", "Hide panel", "Скрытие панели", "Panel ausblenden", "Masquage du panneau", "隐藏面板", "パネルの非表示");
        Translate("diag.stage.PanelClose", "Close panel", "Закрытие панели", "Panel schließen", "Fermeture du panneau", "关闭面板", "パネルを閉じる");
        Translate("diag.stage.ClipWait", "Wait to copy or paste", "Ожидание копирования или вставки", "Warten auf Kopieren oder Einfügen",
            "Attente de copie ou de collage", "等待复制或粘贴", "コピーまたは貼り付けの待機");
        Translate("diag.stage.ClipClipboard", "Clipboard write", "Запись в буфер", "In Zwischenablage schreiben", "Écriture dans le presse-papiers", "写入剪贴板", "クリップボードへの書き込み");
        Translate("diag.stage.ClipFocus", "Paste into target", "Вставка в выбранное окно", "Im Zielfenster einfügen", "Collage dans la fenêtre cible", "粘贴到目标窗口", "対象ウィンドウへの貼り付け");
        Translate("diag.stage.ClipQueueCommit", "Queue update", "Обновление очереди", "Warteschlange aktualisieren", "Mise à jour de la file", "更新队列", "キューの更新");
        Translate("diag.stage.RegionLoad", "Open image for region selection", "Открытие изображения для выбора области", "Bild zur Bereichsauswahl öffnen",
            "Ouverture de l’image pour la sélection", "打开图片以选择区域", "範囲選択用の画像を開く");
        Translate("diag.stage.RegionRecognition", "Recognize text in region", "Распознавание текста в области", "Text im Bereich erkennen",
            "Reconnaissance du texte dans la zone", "识别区域中的文字", "範囲内の文字認識");
        Translate("diag.stage.OcrProbe", "Check OCR engines", "Проверка движков OCR", "OCR-Engines prüfen", "Vérification des moteurs OCR", "检查文字识别引擎", "OCR エンジンの確認");
        Translate("diag.stage.ShutdownHandoff", "Finish pending actions at exit", "Завершение действий при выходе", "Laufende Aktionen beim Beenden abschließen",
            "Fin des actions en cours à la fermeture", "退出时完成待处理操作", "終了時に処理中の操作を完了");
        Translate("diag.stage.ShutdownHistory", "Save history at exit", "Сохранение истории при выходе", "Verlauf beim Beenden speichern",
            "Enregistrement de l’historique à la fermeture", "退出时保存历史记录", "終了時に履歴を保存");

        Translate("diag.reason.Completed", "completed", "завершено", "abgeschlossen", "terminé", "已完成", "完了");
        Translate("diag.reason.Cancelled", "cancelled", "отменено", "abgebrochen", "annulé", "已取消", "キャンセル");
        Translate("diag.reason.TimedOut", "timed out", "истекло время ожидания", "Zeitlimit erreicht", "délai dépassé", "等待超时", "タイムアウト");
        Translate("diag.reason.Rejected", "declined", "отклонено", "abgelehnt", "refusé", "已拒绝", "拒否");
        Translate("diag.reason.Failed", "failed", "ошибка", "fehlgeschlagen", "échec", "失败", "失敗");
        Translate("diag.reason.Busy", "app busy", "приложение занято", "App beschäftigt", "application occupée", "应用正忙", "アプリが処理中");
        Translate("diag.reason.ManualPaste", "manual paste required", "нужна ручная вставка", "manuell einfügen", "collage manuel requis", "需要手动粘贴", "手動で貼り付け");
        Translate("diag.reason.Background", "running in background", "работает в фоне", "läuft im Hintergrund", "en arrière-plan", "在后台运行", "バックグラウンドで実行中");
        Translate("diag.reason.Hotkey", "keyboard shortcut", "сочетание клавиш", "Tastenkürzel", "raccourci clavier", "键盘快捷键", "キーボードショートカット");
        Translate("diag.reason.Tray", "tray icon or menu", "значок или меню в трее", "Infobereichssymbol oder -menü", "icône ou menu système", "托盘图标或菜单", "トレイのアイコンまたはメニュー");
        Translate("diag.reason.Terminal", "launch command", "команда запуска", "Startbefehl", "commande de lancement", "启动命令", "起動コマンド");
        Translate("diag.reason.DesktopEdge", "screen corner", "угол экрана", "Bildschirmecke", "coin de l’écran", "屏幕角落", "画面の隅");
        Translate("diag.reason.Dismissed", "dismissed", "панель убрана", "ausgeblendet", "panneau masqué", "面板已收起", "パネルを非表示");
        Translate("diag.reason.FocusLost", "focus left the panel", "фокус ушёл из панели", "Panel hat den Fokus verloren", "perte du focus du panneau", "面板失去焦点", "パネルからフォーカスが移動");
        Translate("diag.reason.OutsideClick", "clicked outside", "клик вне панели", "außerhalb geklickt", "clic en dehors du panneau", "点击了面板外部", "パネル外をクリック");
        Translate("diag.reason.Handoff", "copy or paste", "копирование или вставка", "Kopieren oder Einfügen", "copie ou collage", "复制或粘贴", "コピーまたは貼り付け");
        Translate("diag.reason.Stopping", "app is shutting down", "приложение завершает работу", "App wird beendet", "fermeture de l’application", "应用正在退出", "アプリの終了中");
    }
}
