namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Supplies protected history transfer and shared password prompt text in all supported languages.</summary>
    private static void AddProtectedArchiveTranslations()
    {
        Translate(
            key: "archive.optionsHint",
            english: "A backup contains clips, queues, collections, trash, recognized text and images. Settings, templates, saved searches and older backups stay here. Restore creates a separate profile with monitoring off.",
            russian: "В копию входят карточки, очереди, коллекции, корзина, распознанный текст и изображения. Настройки, шаблоны, сохранённый поиск и старые копии остаются здесь. При восстановлении создаётся отдельный профиль с отключённым наблюдением.",
            german: "Eine Sicherung enthält Clips, Warteschlangen, Sammlungen, den Papierkorb, erkannten Text und Bilder. Einstellungen, Vorlagen, gespeicherte Suchen und ältere Sicherungen bleiben hier. Die Wiederherstellung erstellt ein eigenes Profil mit deaktivierter Überwachung.",
            french: "La sauvegarde inclut les éléments, les files d’attente, les collections, la corbeille, le texte reconnu et les images. Les réglages, modèles, recherches enregistrées et anciennes sauvegardes restent ici. La restauration crée un profil distinct, avec la surveillance désactivée.",
            chinese: "备份包含剪贴记录、队列、收藏集、回收站、识别文本和图片。设置、模板、已保存的搜索和旧备份保留在此处。恢复时会新建独立配置，并关闭剪贴板监控。",
            japanese: "バックアップにはクリップ、キュー、コレクション、ごみ箱、認識したテキスト、画像が含まれます。設定、テンプレート、保存済みの検索、古いバックアップはここに残ります。復元時は監視がオフの別プロファイルを作成します。");
        Translate(
            key: "archive.exportPlain",
            english: "Back up without encryption…",
            russian: "Создать копию без шифрования…",
            german: "Unverschlüsselt sichern…",
            french: "Sauvegarder sans chiffrement…",
            chinese: "创建未加密备份…",
            japanese: "暗号化せずにバックアップ…");
        Translate(
            key: "archive.exportProtected",
            english: "Back up with password…",
            russian: "Создать копию с паролем…",
            german: "Mit Passwort sichern…",
            french: "Sauvegarder avec un mot de passe…",
            chinese: "创建密码保护的备份…",
            japanese: "パスワード付きでバックアップ…");
        Translate(
            key: "archive.authenticationFailed",
            english: "The password is incorrect or the protected backup is damaged.",
            russian: "Неверный пароль или защищённая копия повреждена.",
            german: "Das Passwort ist falsch oder die geschützte Sicherung ist beschädigt.",
            french: "Le mot de passe est incorrect ou la sauvegarde protégée est endommagée.",
            chinese: "密码错误，或受保护的备份已损坏。",
            japanese: "パスワードが違うか、保護されたバックアップが破損しています。");
        Translate(
            key: "archive.protectedInvalid",
            english: "The protected backup is incomplete, damaged or unsupported.",
            russian: "Защищённая копия неполная, повреждена или имеет неподдерживаемый формат.",
            german: "Die geschützte Sicherung ist unvollständig, beschädigt oder wird nicht unterstützt.",
            french: "La sauvegarde protégée est incomplète, endommagée ou non prise en charge.",
            chinese: "受保护的备份不完整、已损坏或不受支持。",
            japanese: "保護されたバックアップが不完全、破損、または未対応の形式です。");
        Translate(
            key: "archive.protectionUnavailable",
            english: "Password-protected backups are unavailable on this system.",
            russian: "На этой системе копии с паролем недоступны.",
            german: "Passwortgeschützte Sicherungen sind auf diesem System nicht verfügbar.",
            french: "Les sauvegardes protégées par mot de passe ne sont pas disponibles sur ce système.",
            chinese: "此系统不支持密码保护的备份。",
            japanese: "このシステムではパスワード付きのバックアップを利用できません。");

        Translate(
            key: "password.create",
            english: "Protect with a password",
            russian: "Защита паролем",
            german: "Mit einem Passwort schützen",
            french: "Protéger par mot de passe",
            chinese: "设置保护密码",
            japanese: "パスワードで保護");
        Translate(
            key: "password.open",
            english: "Enter the password",
            russian: "Введите пароль",
            german: "Passwort eingeben",
            french: "Saisir le mot de passe",
            chinese: "输入密码",
            japanese: "パスワードを入力");
        Translate(
            key: "password.createHint",
            english: "Choose a long, unique password. You will need it to open the protected file.",
            russian: "Выберите длинный уникальный пароль. Он понадобится для открытия защищённого файла.",
            german: "Wählen Sie ein langes, einzigartiges Passwort. Sie benötigen es, um die geschützte Datei zu öffnen.",
            french: "Choisissez un mot de passe long et unique. Vous en aurez besoin pour ouvrir le fichier protégé.",
            chinese: "请选择较长且不重复使用的密码。打开受保护的文件时需要此密码。",
            japanese: "長く、他では使っていないパスワードを選んでください。保護されたファイルを開くときに必要です。");
        Translate(
            key: "password.openHint",
            english: "Use the password chosen when the file was protected.",
            russian: "Введите пароль, который указали при защите файла.",
            german: "Geben Sie das beim Schützen der Datei gewählte Passwort ein.",
            french: "Utilisez le mot de passe choisi lors de la protection du fichier.",
            chinese: "请输入保护文件时设置的密码。",
            japanese: "ファイルを保護したときに設定したパスワードを入力してください。");
        Translate(
            key: "password.label",
            english: "Password",
            russian: "Пароль",
            german: "Passwort",
            french: "Mot de passe",
            chinese: "密码",
            japanese: "パスワード");
        Translate(
            key: "password.confirmation",
            english: "Repeat password",
            russian: "Повторите пароль",
            german: "Passwort wiederholen",
            french: "Répéter le mot de passe",
            chinese: "再次输入密码",
            japanese: "パスワード（確認）");
        Translate(
            key: "password.continue",
            english: "Continue",
            russian: "Продолжить",
            german: "Weiter",
            french: "Continuer",
            chinese: "继续",
            japanese: "続ける");
        Translate(
            key: "password.invalid",
            english: "Enter a valid password.",
            russian: "Введите допустимый пароль.",
            german: "Geben Sie ein gültiges Passwort ein.",
            french: "Saisissez un mot de passe valide.",
            chinese: "请输入有效的密码。",
            japanese: "有効なパスワードを入力してください。");
        Translate(
            key: "password.mismatch",
            english: "The passwords do not match.",
            russian: "Пароли не совпадают.",
            german: "Die Passwörter stimmen nicht überein.",
            french: "Les mots de passe ne correspondent pas.",
            chinese: "两次输入的密码不一致。",
            japanese: "パスワードが一致しません。");
    }
}
