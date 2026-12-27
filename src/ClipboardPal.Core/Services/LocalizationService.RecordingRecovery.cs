namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the labels for keeping or discarding an unsaved recording.</summary>
    private static void AddRecordingRecoveryTranslations()
    {
        Translate("shot.record.recovery.title", "Unsaved recording", "Несохранённая запись",
            "Nicht gespeicherte Aufnahme", "Enregistrement non sauvegardé", "未保存的录制", "未保存の録画");
        Translate("shot.record.recovery.cancelled",
            "No destination selected. Your recording is still available.",
            "Место сохранения не выбрано. Запись ещё можно сохранить.",
            "Kein Speicherort ausgewählt. Sie können die Aufnahme noch speichern.",
            "Aucun emplacement sélectionné. Vous pouvez encore sauvegarder l’enregistrement.",
            "未选择保存位置。录制仍可保存。", "保存先が選択されていません。録画はまだ保存できます。");
        Translate("shot.record.recovery.failed",
            "Couldn’t save the recording. Try again or choose another location.",
            "Запись не сохранилась. Повторите попытку или выберите другое место.",
            "Die Aufnahme konnte nicht gespeichert werden. Versuchen Sie es erneut oder wählen Sie einen anderen Speicherort.",
            "La sauvegarde a échoué. Réessayez ou choisissez un autre emplacement.",
            "无法保存录制。请重试或选择其他位置。", "録画を保存できませんでした。再試行するか、別の保存先を選択してください。");
        Translate("shot.record.recovery.close",
            "Save the recording or choose Discard recording to close.",
            "Чтобы закрыть окно, сохраните запись или нажмите «Не сохранять».",
            "Zum Schließen speichern Sie die Aufnahme oder wählen Sie „Aufnahme verwerfen“.",
            "Pour fermer, enregistrez la vidéo ou choisissez « Supprimer l’enregistrement ».",
            "请保存录制或选择“丢弃录制”再关闭。", "保存するか「録画を破棄」を選んで閉じてください。");
        Translate("shot.record.recovery.retry", "Retry save", "Повторить сохранение", "Speichern erneut versuchen",
            "Réessayer", "重试保存", "保存を再試行");
        Translate("shot.record.recovery.discard", "Discard recording", "Не сохранять", "Aufnahme verwerfen",
            "Supprimer l’enregistrement", "丢弃录制", "録画を破棄");
    }
}
