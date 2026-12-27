namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels and outcomes for reviewing a change to history retention.</summary>
    private static void AddRetentionPreviewStrings()
    {
        Translate("history.retention.review", "Review and apply…", "Проверить и применить…", "Prüfen und anwenden…",
            "Vérifier et appliquer…", "检查后应用…", "確認して適用…");
        Translate("history.retention.apply", "Apply changes", "Применить изменения", "Änderungen anwenden",
            "Appliquer les modifications", "应用更改", "変更を適用");
        Translate("history.retention.discard", "Discard changes", "Отменить изменения", "Änderungen verwerfen",
            "Annuler les modifications", "放弃更改", "変更を破棄");
        Translate("history.retention.trash", "Unpinned cards to move to Trash: {0}.",
            "В корзину будут перемещены незакреплённые карточки ({0}).",
            "Nicht angeheftete Karten, die in den Papierkorb verschoben werden: {0}.",
            "Cartes non épinglées à déplacer dans la corbeille : {0}.",
            "将移入回收站的未固定卡片：{0} 张。", "ゴミ箱に移動するピン留めされていないカードは {0} 件です。");
        Translate("history.retention.delete", "Unpinned cards to permanently delete: {0}.",
            "Будут удалены безвозвратно незакреплённые карточки ({0}).",
            "Nicht angeheftete Karten, die endgültig gelöscht werden: {0}.",
            "Cartes non épinglées à supprimer définitivement : {0}.",
            "将永久删除的未固定卡片：{0} 张。", "完全に削除するピン留めされていないカードは {0} 件です。");
        Translate("history.retention.none", "No cards will be removed by this change.",
            "При применении этих настроек ни одна карточка не будет удалена.",
            "Durch diese Änderung werden keine Karten entfernt.", "Aucune carte ne sera retirée avec cette modification.",
            "此次更改不会移除任何卡片。", "この変更で削除されるカードはありません。");
        Translate("history.retention.applied", "History retention settings applied.", "Настройки хранения истории применены.",
            "Die Aufbewahrungseinstellungen für den Verlauf wurden angewendet.",
            "Les réglages de conservation de l’historique ont été appliqués.", "历史保留设置已应用。", "履歴の保存設定を適用しました。");
        Translate("history.retention.saving", "Saving current history before applying the settings…",
            "Сохраняем текущую историю перед применением настроек…",
            "Der aktuelle Verlauf wird gespeichert, bevor die Einstellungen angewendet werden…",
            "Enregistrement de l’historique actuel avant l’application des réglages…",
            "正在保存当前历史记录，以便应用设置…", "設定を適用する前に現在の履歴を保存しています…");
        Translate("history.retention.saveFailed", "Could not save the current history. Review and apply the change again to retry.",
            "Не удалось сохранить текущую историю. Чтобы повторить попытку, проверьте и примените изменения ещё раз.",
            "Der aktuelle Verlauf konnte nicht gespeichert werden. Prüfen Sie die Änderung und wenden Sie sie erneut an.",
            "Impossible d’enregistrer l’historique actuel. Vérifiez et appliquez à nouveau la modification pour réessayer.",
            "无法保存当前历史记录。请重新检查并应用更改。", "現在の履歴を保存できませんでした。変更を再確認して適用してください。");
        Translate("history.retention.stale", "History or its settings changed. Review the change again.",
            "История или её настройки изменились. Проверьте изменения ещё раз.",
            "Der Verlauf oder seine Einstellungen wurden geändert. Prüfen Sie die Änderung erneut.",
            "L’historique ou ses réglages ont changé. Vérifiez à nouveau la modification.",
            "历史记录或其设置已更改。请重新检查更改。", "履歴またはその設定が変わりました。変更を再確認してください。");
        Translate("history.retention.blocked", "History is unavailable for review. Try again when it is ready.",
            "История недоступна для проверки. Повторите попытку, когда она будет доступна.",
            "Der Verlauf kann derzeit nicht geprüft werden. Versuchen Sie es erneut, sobald er verfügbar ist.",
            "L’historique ne peut pas être vérifié pour le moment. Réessayez lorsqu’il sera disponible.",
            "历史记录暂不可检查。请在可用时重试。", "現在は履歴を確認できません。利用できるようになってから再試行してください。");
        Translate("history.retention.unavailableCards",
            "Some cards are hidden because their PNGs are missing. Restore the files and restart ClipboardPal to review the change.",
            "Часть карточек скрыта из-за отсутствующих PNG. Верните файлы и перезапустите ClipboardPal, чтобы проверить изменения.",
            "Einige Karten sind wegen fehlender PNG-Dateien ausgeblendet. Stellen Sie die Dateien wieder her und starten Sie ClipboardPal neu, um die Änderung zu prüfen.",
            "Certaines cartes sont masquées car leurs fichiers PNG sont manquants. Restaurez les fichiers et redémarrez ClipboardPal pour vérifier la modification.",
            "部分卡片因缺少 PNG 文件而隐藏。请恢复文件并重启 ClipboardPal，再检查更改。",
            "PNG ファイルが見つからないため、一部のカードが非表示です。ファイルを復元して ClipboardPal を再起動し、変更を確認してください。");
    }
}
