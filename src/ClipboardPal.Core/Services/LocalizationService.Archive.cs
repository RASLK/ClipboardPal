namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Describes exactly which data is copied and which profile will be affected.</summary>
    static partial void AddArchiveTranslations()
    {
        Translate("archive.title", "History backup", "Резервная копия истории", "Sicherung des Verlaufs",
            "Sauvegarde de l’historique", "历史记录备份", "履歴のバックアップ");
        Translate("archive.hint",
            "The unencrypted file includes clips, trash, OCR, images and manual collections. Settings and templates stay here. Restore creates a separate profile.",
            "В копию без шифрования входят карточки, корзина, распознанный текст, изображения и ручные коллекции. Настройки и шаблоны остаются здесь. Восстановление создаёт отдельный профиль.",
            "Die unverschlüsselte Datei enthält Clips, Papierkorb, OCR, Bilder und manuelle Sammlungen. Einstellungen und Vorlagen bleiben hier. Die Wiederherstellung erstellt ein eigenes Profil.",
            "La copie non chiffrée inclut les éléments, la corbeille, le texte reconnu, les images et les collections manuelles. Les réglages et modèles restent ici. La restauration crée un profil distinct.",
            "未加密的文件包含剪贴记录、回收站、识别文本、图片和手动收藏集。设置及模板保留在此处。恢复时会新建独立配置。",
            "暗号化されていないファイルにクリップ、ごみ箱、認識テキスト、画像、手動コレクションを含めます。設定とテンプレートはここに残ります。復元時は別のプロファイルを作成します。");
        Translate("archive.omittedMemberships", "Skipped {0} references to deleted clips", "Пропущено ссылок на удалённые карточки — {0}",
            "{0} Verweise auf gelöschte Clips übersprungen", "{0} références à des éléments supprimés ignorées",
            "已跳过 {0} 个已删除记录的引用", "削除済みクリップへの参照を {0} 件スキップしました");
        Translate("archive.export", "Back up history…", "Создать копию…", "Sicherung erstellen…",
            "Sauvegarder…", "创建备份…", "バックアップを作成…");
        Translate("archive.restore", "Restore to new profile…", "Восстановить в новый профиль…", "In neuem Profil wiederherstellen…",
            "Restaurer dans un nouveau profil…", "恢复到新配置…", "新しいプロファイルに復元…");
        Translate("archive.open", "Open a ClipboardPal backup", "Открыть копию ClipboardPal", "ClipboardPal-Sicherung öffnen",
            "Ouvrir une sauvegarde ClipboardPal", "打开 ClipboardPal 备份", "ClipboardPal のバックアップを開く");
        Translate("archive.folder", "Choose a backup folder", "Выберите папку для копии", "Sicherungsordner auswählen",
            "Choisir un dossier de sauvegarde", "选择备份文件夹", "バックアップ先を選択");
        Translate("archive.parent", "Choose where to create a new profile", "Где создать новый профиль", "Speicherort für neues Profil wählen",
            "Choisir où créer le nouveau profil", "选择新配置的位置", "新しいプロファイルの作成先を選択");
        Translate("archive.exporting", "Backing up history…", "Создаём копию истории…", "Verlauf wird gesichert…",
            "Sauvegarde en cours…", "正在备份历史记录…", "履歴をバックアップ中…");
        Translate("archive.restoring", "Checking and restoring the backup…", "Проверяем и восстанавливаем копию…",
            "Sicherung wird geprüft und wiederhergestellt…", "Vérification et restauration…", "正在检查并恢复备份…", "バックアップを確認して復元中…");
        Translate("archive.exported", "Saved {0} · Clips {1} · Images {2}", "Создан файл {0} · Карточек {1} · Изображений {2}",
            "{0} gespeichert · Clips {1} · Bilder {2}", "Fichier {0} créé · Éléments {1} · Images {2}", "已保存 {0} · 记录 {1} · 图片 {2}", "{0} を保存 · クリップ {1} · 画像 {2}");
        Translate("archive.restored", "New profile {0} · Clips {1} · Images {2}. Your current profile is unchanged.",
            "Создан профиль {0} · Карточек {1} · Изображений {2}. Текущий профиль остался прежним.",
            "Neues Profil {0} · Clips {1} · Bilder {2}. Das aktuelle Profil bleibt unverändert.",
            "Nouveau profil {0} · Éléments {1} · Images {2}. Votre profil actuel reste inchangé.",
            "新配置 {0} · 记录 {1} · 图片 {2}。当前配置未更改。", "新規プロファイル {0} · クリップ {1} · 画像 {2}。現在のプロファイルに変更はありません。");
        Translate("archive.flushFailed", "History could not be saved. Check diagnostics before retrying.",
            "Не удалось записать историю. Перед повтором проверьте диагностику.",
            "Verlauf konnte nicht gespeichert werden. Prüfen Sie die Diagnose.", "Échec de l’enregistrement de l’historique. Vérifiez le diagnostic.",
            "无法保存历史记录。请先查看诊断信息。", "履歴を保存できません。診断を確認してください。");
        Translate("archive.exportFailed", "Backup failed. Check image availability, free space and the destination folder.",
            "Не удалось создать копию. Проверьте доступность изображений, свободное место и папку назначения.",
            "Sicherung fehlgeschlagen. Prüfen Sie Bilder, freien Speicher und Zielordner.",
            "Échec de la sauvegarde. Vérifiez les images, l’espace libre et le dossier cible.",
            "备份失败。请检查图片、可用空间和目标文件夹。", "バックアップできません。画像、空き容量と保存先を確認してください。");
        Translate("archive.restoreFailed", "Could not restore. Check the backup and destination. The current profile is unchanged.",
            "Не удалось восстановить историю. Проверьте копию и папку назначения. Текущий профиль остался прежним.",
            "Wiederherstellung fehlgeschlagen. Prüfen Sie Sicherung und Ziel. Das aktuelle Profil bleibt unverändert.",
            "Échec de la restauration. Vérifiez la sauvegarde et le dossier. Le profil actuel est inchangé.",
            "无法恢复。请检查备份和目标文件夹。当前配置未更改。", "復元できません。バックアップと保存先を確認してください。現在のプロファイルに変更はありません。");
        Translate("archive.cancelled", "Transfer cancelled or timed out.", "Операция отменена или истекло время ожидания.",
            "Vorgang abgebrochen oder Zeitlimit erreicht.", "Opération annulée ou délai dépassé.", "操作已取消或超时。", "操作がキャンセルされたか時間切れになりました。");
    }
}
