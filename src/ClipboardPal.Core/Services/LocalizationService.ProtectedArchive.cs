namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Supplies protected history transfer and shared password prompt text in all supported languages.</summary>
    private static void AddProtectedArchiveTranslations()
    {
        Translate("archive.optionsHint",
            "A backup contains clips, queues, collections, trash, recognized text and images. Settings, templates, saved searches and older backups stay here. Restore creates a separate profile with monitoring off.",
            "В копию входят карточки, очереди, коллекции, корзина, распознанный текст и изображения. Настройки, шаблоны, сохранённый поиск и старые копии остаются здесь. При восстановлении создаётся отдельный профиль с отключённым наблюдением.",
            "Eine Sicherung enthält Clips, Warteschlangen, Sammlungen, den Papierkorb, erkannten Text und Bilder. Einstellungen, Vorlagen, gespeicherte Suchen und ältere Sicherungen bleiben hier. Die Wiederherstellung erstellt ein eigenes Profil mit deaktivierter Überwachung.",
            "La sauvegarde inclut les éléments, les files d’attente, les collections, la corbeille, le texte reconnu et les images. Les réglages, modèles, recherches enregistrées et anciennes sauvegardes restent ici. La restauration crée un profil distinct, avec la surveillance désactivée.",
            "备份包含剪贴记录、队列、收藏集、回收站、识别文本和图片。设置、模板、已保存的搜索和旧备份保留在此处。恢复时会新建独立配置，并关闭剪贴板监控。",
            "バックアップにはクリップ、キュー、コレクション、ごみ箱、認識したテキスト、画像が含まれます。設定、テンプレート、保存済みの検索、古いバックアップはここに残ります。復元時は監視がオフの別プロファイルを作成します。");
        Translate("archive.exportPlain", "Back up without encryption…", "Создать копию без шифрования…", "Unverschlüsselt sichern…",
            "Sauvegarder sans chiffrement…", "创建未加密备份…", "暗号化せずにバックアップ…");
        Translate("archive.exportProtected", "Back up with password…", "Создать копию с паролем…", "Mit Passwort sichern…",
            "Sauvegarder avec un mot de passe…", "创建密码保护的备份…", "パスワード付きでバックアップ…");
        Translate("archive.authenticationFailed", "The password is incorrect or the protected backup is damaged.",
            "Неверный пароль или защищённая копия повреждена.", "Das Passwort ist falsch oder die geschützte Sicherung ist beschädigt.",
            "Le mot de passe est incorrect ou la sauvegarde protégée est endommagée.", "密码错误，或受保护的备份已损坏。",
            "パスワードが違うか、保護されたバックアップが破損しています。");
        Translate("archive.protectedInvalid", "The protected backup is incomplete, damaged or unsupported.",
            "Защищённая копия неполная, повреждена или имеет неподдерживаемый формат.",
            "Die geschützte Sicherung ist unvollständig, beschädigt oder wird nicht unterstützt.",
            "La sauvegarde protégée est incomplète, endommagée ou non prise en charge.", "受保护的备份不完整、已损坏或不受支持。",
            "保護されたバックアップが不完全、破損、または未対応の形式です。");
        Translate("archive.protectionUnavailable", "Password-protected backups are unavailable on this system.",
            "На этой системе копии с паролем недоступны.", "Passwortgeschützte Sicherungen sind auf diesem System nicht verfügbar.",
            "Les sauvegardes protégées par mot de passe ne sont pas disponibles sur ce système.", "此系统不支持密码保护的备份。",
            "このシステムではパスワード付きのバックアップを利用できません。");

        Translate("password.create", "Protect with a password", "Защита паролем", "Mit einem Passwort schützen",
            "Protéger par mot de passe", "设置保护密码", "パスワードで保護");
        Translate("password.open", "Enter the password", "Введите пароль", "Passwort eingeben",
            "Saisir le mot de passe", "输入密码", "パスワードを入力");
        Translate("password.createHint", "Choose a long, unique password. You will need it to open the protected file.",
            "Выберите длинный уникальный пароль. Он понадобится для открытия защищённого файла.",
            "Wählen Sie ein langes, einzigartiges Passwort. Sie benötigen es, um die geschützte Datei zu öffnen.",
            "Choisissez un mot de passe long et unique. Vous en aurez besoin pour ouvrir le fichier protégé.",
            "请选择较长且不重复使用的密码。打开受保护的文件时需要此密码。",
            "長く、他では使っていないパスワードを選んでください。保護されたファイルを開くときに必要です。");
        Translate("password.openHint", "Use the password chosen when the file was protected.",
            "Введите пароль, который указали при защите файла.", "Geben Sie das beim Schützen der Datei gewählte Passwort ein.",
            "Utilisez le mot de passe choisi lors de la protection du fichier.", "请输入保护文件时设置的密码。",
            "ファイルを保護したときに設定したパスワードを入力してください。");
        Translate("password.label", "Password", "Пароль", "Passwort", "Mot de passe", "密码", "パスワード");
        Translate("password.confirmation", "Repeat password", "Повторите пароль", "Passwort wiederholen",
            "Répéter le mot de passe", "再次输入密码", "パスワード（確認）");
        Translate("password.continue", "Continue", "Продолжить", "Weiter", "Continuer", "继续", "続ける");
        Translate("password.invalid", "Enter a valid password.", "Введите допустимый пароль.", "Geben Sie ein gültiges Passwort ein.",
            "Saisissez un mot de passe valide.", "请输入有效的密码。", "有効なパスワードを入力してください。");
        Translate("password.mismatch", "The passwords do not match.", "Пароли не совпадают.", "Die Passwörter stimmen nicht überein.",
            "Les mots de passe ne correspondent pas.", "两次输入的密码不一致。", "パスワードが一致しません。");
    }
}
