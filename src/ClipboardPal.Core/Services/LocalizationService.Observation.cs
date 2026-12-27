namespace ClipboardPal.Core.Services;

public partial class LocalizationService
{
    /// <summary>Names the local capture controls separately from operating system permissions.</summary>
    private static void AddObservationTranslations()
    {
        Translate("observe.empty", "Copy text or an image in another app to start your history.",
            "Скопируйте текст или изображение в другом приложении, чтобы начать историю.",
            "Kopieren Sie Text oder ein Bild in einer anderen App, um den Verlauf zu starten.",
            "Copiez du texte ou une image dans une autre application pour commencer.",
            "在其他应用中复制文字或图片，即可开始记录。", "別のアプリでテキストや画像をコピーすると履歴に表示されます。");
        Translate("observe.empty.text", "Copy text in another app to start your history. Image capture is off.",
            "Скопируйте текст в другом приложении. Сохранение изображений выключено.",
            "Kopieren Sie Text in einer anderen App. Bilder werden nicht gespeichert.",
            "Copiez du texte dans une autre application. Les images ne sont pas enregistrées.",
            "在其他应用中复制文字即可开始记录。图片记录已关闭。", "別のアプリでテキストをコピーしてください。画像の保存はオフです。");
        Translate("observe.off", "History off", "Сбор выключен", "Verlauf aus", "Historique inactif", "记录已关闭", "履歴オフ");
        Translate("observe.blocked", "Reading off", "Чтение выкл.", "Lesen aus", "Lecture inactive", "读取已关闭", "読み取りオフ");
        Translate("observe.off.help", "History is off. Enable monitoring in Settings → General.",
            "Сбор истории выключен. Включите его в настройках в разделе «Основные».",
            "Verlauf aus. Aktivieren Sie die Überwachung unter Einstellungen → Allgemein.",
            "Historique désactivé. Activez le suivi dans Réglages → Général.",
            "历史记录已关闭。请在设置 → 常规中启用监控。", "履歴はオフです。設定 → 一般で監視をオンにしてください。");
        Translate("observe.blocked.help", "Clipboard reading is off. Allow it in Settings → Permissions.",
            "Чтение буфера выключено. Включите его в настройках в разделе «Разрешения».",
            "Lesen deaktiviert. Erlauben Sie es unter Einstellungen → Berechtigungen.",
            "Lecture désactivée. Autorisez-la dans Réglages → Autorisations.",
            "已禁止读取剪贴板。请在设置 → 权限中允许读取。", "読み取りはオフです。設定 → 権限でクリップボードの読み取りを許可してください。");
        Translate("observe.paused", "History paused until {0:HH:mm}. Resume from the tray menu.",
            "Сбор приостановлен до {0:HH:mm}. Возобновить можно в меню значка ClipboardPal.",
            "Verlauf bis {0:HH:mm} pausiert. Im Symbolmenü fortsetzen.",
            "Historique en pause jusqu’à {0:HH:mm}. Reprenez via le menu de l’icône.",
            "已暂停记录至 {0:HH:mm}。可从托盘菜单恢复。", "履歴は {0:HH:mm} まで一時停止中です。トレイメニューで再開できます。");
        Translate("observe.pause", "Pause history for 15 minutes", "Приостановить сбор на 15 минут",
            "Verlauf 15 Minuten pausieren", "Suspendre l’historique pendant 15 min",
            "暂停记录 15 分钟", "履歴を15分間一時停止");
        Translate("observe.resume", "Resume history", "Возобновить сбор истории",
            "Verlauf fortsetzen", "Reprendre l’historique", "恢复记录", "履歴を再開");
        Translate("observe.unavailable", "Shortcut unavailable", "Сочетание недоступно",
            "Kürzel nicht verfügbar", "Raccourci indisponible", "快捷键不可用", "ショートカットは使用できません");
    }
}
