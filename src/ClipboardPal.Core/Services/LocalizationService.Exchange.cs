namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Describes deliberate single-clip transfers and their local outcomes in every UI language.</summary>
    private static void AddExchangeTranslations()
    {
        Translate(
            key: "exchange.changeSource",
            english: "Choose another transfer",
            russian: "Выбрать другую передачу",
            german: "Andere Übertragung wählen",
            french: "Choisir un autre transfert",
            chinese: "选择其他传输",
            japanese: "別の転送を選ぶ");
        Translate(
            key: "exchange.copyCode",
            english: "Copy code",
            russian: "Скопировать код",
            german: "Code kopieren",
            french: "Copier le code",
            chinese: "复制代码",
            japanese: "コードをコピー");
        Translate(
            key: "exchange.copied",
            english: "Code copied",
            russian: "Код скопирован",
            german: "Code kopiert",
            french: "Code copié",
            chinese: "代码已复制",
            japanese: "コピーしました");
        Translate(
            key: "exchange.copyUnconfirmed",
            english: "Copy unconfirmed · Retry",
            russian: "Копирование не подтверждено · Повторить",
            german: "Kopie unbestätigt · Wiederholen",
            french: "Copie non confirmée · Réessayer",
            chinese: "复制未确认 · 重试",
            japanese: "コピーを確認できません · 再試行");
        Translate(
            key: "exchange.send",
            english: "Share selected text…",
            russian: "Отправить выбранный текст…",
            german: "Ausgewählten Text teilen…",
            french: "Partager le texte sélectionné…",
            chinese: "分享所选文本…",
            japanese: "選択したテキストを送信…");
        Translate(
            key: "exchange.receive",
            english: "Receive text…",
            russian: "Получить текст…",
            german: "Text empfangen…",
            french: "Recevoir du texte…",
            chinese: "接收文本…",
            japanese: "テキストを受信…");
        Translate(
            key: "exchange.out",
            english: "Share text",
            russian: "Отправить текст",
            german: "Text teilen",
            french: "Partager du texte",
            chinese: "分享文本",
            japanese: "テキストを送信");
        Translate(
            key: "exchange.in",
            english: "Receive text",
            russian: "Получить текст",
            german: "Text empfangen",
            french: "Recevoir du texte",
            chinese: "接收文本",
            japanese: "テキストを受信");
        Translate(
            key: "exchange.privacy",
            english: "One encrypted text. Receive within seven days. Share the password separately.",
            russian: "Один текст под паролем. На приём есть 7 дней. Передайте пароль отдельно.",
            german: "Ein Text mit Passwort. Sieben Tage zum Empfang. Passwort getrennt senden.",
            french: "Un texte protégé pendant le transfert. Réception sous sept jours. Envoyez le mot de passe séparément.",
            chinese: "仅传输一条加密文本，七天内可接收。请单独发送密码。",
            japanese: "暗号化したテキストを1件、7日以内に受信できます。パスワードは別に伝えてください。");
        Translate(
            key: "exchange.preview",
            english: "Text only · no automatic paste",
            russian: "Только текст, без автовставки",
            german: "Nur Text · kein automatisches Einfügen",
            french: "Texte seul, sans collage automatique",
            chinese: "仅文本，不会自动粘贴",
            japanese: "テキストのみ・自動ペーストなし");
        Translate(
            key: "exchange.route",
            english: "Transfer method",
            russian: "Способ передачи",
            german: "Übertragungsweg",
            french: "Mode de transfert",
            chinese: "传输方式",
            japanese: "転送方法");
        Translate(
            key: "exchange.file",
            english: "Encrypted file",
            russian: "Защищённый файл",
            german: "Verschlüsselte Datei",
            french: "Fichier chiffré",
            chinese: "加密文件",
            japanese: "暗号化ファイル");
        Translate(
            key: "exchange.lan",
            english: "Nearby device · local network",
            russian: "Устройство в локальной сети",
            german: "Gerät im lokalen Netzwerk",
            french: "Appareil du réseau local",
            chinese: "局域网设备",
            japanese: "ローカルネットワークの端末");
        Translate(
            key: "exchange.server",
            english: "My server · WebDAV",
            russian: "Свой сервер · WebDAV",
            german: "Eigener Server · WebDAV",
            french: "Mon serveur · WebDAV",
            chinese: "自己的服务器 · WebDAV",
            japanese: "自分のサーバー · WebDAV");
        Translate(
            key: "exchange.interface",
            english: "This device’s address",
            russian: "Адрес этого устройства",
            german: "Adresse dieses Geräts",
            french: "Adresse de cet appareil",
            chinese: "本机地址",
            japanese: "この端末のアドレス");
        Translate(
            key: "exchange.code",
            english: "Transfer code",
            russian: "Код передачи",
            german: "Übertragungscode",
            french: "Code de transfert",
            chinese: "传输码",
            japanese: "転送コード");
        Translate(
            key: "exchange.folder",
            english: "HTTPS address of the WebDAV folder",
            russian: "HTTPS-адрес папки WebDAV",
            german: "HTTPS-Adresse des WebDAV-Ordners",
            french: "Adresse HTTPS du dossier WebDAV",
            chinese: "WebDAV 文件夹的 HTTPS 地址",
            japanese: "WebDAV フォルダーの HTTPS アドレス");
        Translate(
            key: "exchange.user",
            english: "Server login",
            russian: "Логин сервера",
            german: "Anmeldename",
            french: "Identifiant du serveur",
            chinese: "服务器用户名",
            japanese: "サーバーのユーザー名");
        Translate(
            key: "exchange.secret",
            english: "App password",
            russian: "Пароль приложения",
            german: "App-Passwort",
            french: "Mot de passe d’application",
            chinese: "应用密码",
            japanese: "アプリパスワード");
        Translate(
            key: "exchange.allow",
            english: "Allow this device",
            russian: "Разрешить этому устройству",
            german: "Dieses Gerät zulassen",
            french: "Autoriser cet appareil",
            chinese: "允许此设备",
            japanese: "この端末を許可");
        Translate(
            key: "exchange.lanOut",
            english: "Choose a private network. Give the other device your code, then confirm its address.",
            russian: "Выберите сеть. Передайте код другому устройству и подтвердите его адрес.",
            german: "Privates Netz wählen, Code weitergeben und Adresse des anderen Geräts bestätigen.",
            french: "Choisissez un réseau privé. Transmettez le code et confirmez l’adresse de l’autre appareil.",
            chinese: "选择专用网络。将代码发送到另一台设备，再确认其地址。",
            japanese: "プライベートネットワークを選択し、コードを相手に伝えてアドレスを確認します。");
        Translate(
            key: "exchange.lanIn",
            english: "Enter the sender’s two-minute code on the same local network.",
            russian: "В той же сети введите код отправителя. Он действует две минуты.",
            german: "Im selben Netz den zwei Minuten gültigen Code des Absenders eingeben.",
            french: "Sur le même réseau, saisissez le code valable deux minutes.",
            chinese: "请在同一局域网输入发送方的代码，有效期两分钟。",
            japanese: "同じネットワークで、送信者の2分間有効なコードを入力します。");
        Translate(
            key: "exchange.webHint",
            english: "Use a trusted folder. Credentials are used once. Remove the encrypted file on your server when done.",
            russian: "Выберите доверенную папку. Доступ не запоминается. После обмена удалите файл на сервере.",
            german: "Vertrauenswürdigen Ordner nutzen. Zugangsdaten gelten einmal. Datei danach auf dem Server löschen.",
            french: "Utilisez un dossier de confiance. Identifiants non enregistrés. Supprimez ensuite le fichier du serveur.",
            chinese: "请选择可信文件夹。凭据不会保存。完成后请删除服务器上的文件。",
            japanese: "信頼できるフォルダーを指定します。認証情報は保存しません。転送後にサーバーのファイルを削除してください。");
        Translate(
            key: "exchange.fileOut",
            english: "Save a new .clipshare file. Existing files are kept.",
            russian: "Сохраните новый файл .clipshare. Существующие файлы останутся на месте.",
            german: "Neue .clipshare-Datei speichern. Bestehende Dateien bleiben erhalten.",
            french: "Enregistrez un nouveau fichier .clipshare. Les fichiers existants sont conservés.",
            chinese: "保存新的 .clipshare 文件。不会覆盖已有文件。",
            japanese: "新しい .clipshare ファイルを保存します。既存のファイルは保持されます。");
        Translate(
            key: "exchange.fileIn",
            english: "Open a .clipshare file and review the text before adding it to history.",
            russian: "Откройте файл .clipshare и проверьте текст перед добавлением в историю.",
            german: "Eine .clipshare-Datei öffnen und den Text vor der Übernahme prüfen.",
            french: "Ouvrez un fichier .clipshare et vérifiez le texte avant l’ajout.",
            chinese: "打开 .clipshare 文件，查看文本后再添加到历史记录。",
            japanese: ".clipshare ファイルを開き、内容を確認してから履歴に追加します。");
        Translate(
            key: "exchange.noNetwork",
            english: "No private IPv4 address. Connect to a local network and choose this method again.",
            russian: "Нет частного IPv4-адреса. Подключитесь к сети и выберите способ заново.",
            german: "Keine private IPv4-Adresse. Mit einem lokalen Netz verbinden und erneut auswählen.",
            french: "Aucune adresse IPv4 privée. Connectez-vous au réseau local et réessayez.",
            chinese: "没有专用 IPv4 地址。请连接局域网后重新选择。",
            japanese: "プライベート IPv4 アドレスがありません。接続して再選択してください。");
        Translate(
            key: "exchange.import",
            english: "Add to history",
            russian: "Добавить в историю",
            german: "Zum Verlauf hinzufügen",
            french: "Ajouter à l’historique",
            chinese: "添加到历史记录",
            japanese: "履歴に追加");
        Translate(
            key: "exchange.encrypt",
            english: "Set password and send…",
            russian: "Задать пароль и отправить…",
            german: "Passwort festlegen und senden…",
            french: "Définir un mot de passe et envoyer…",
            chinese: "设置密码并发送…",
            japanese: "パスワードを設定して送信…");
        Translate(
            key: "exchange.fetch",
            english: "Open for review…",
            russian: "Открыть для просмотра…",
            german: "Zur Prüfung öffnen…",
            french: "Ouvrir pour vérifier…",
            chinese: "打开并预览…",
            japanese: "開いて確認…");
        Translate(
            key: "exchange.working",
            english: "Preparing transfer…",
            russian: "Подготовка передачи…",
            german: "Übertragung wird vorbereitet…",
            french: "Préparation du transfert…",
            chinese: "正在准备传输…",
            japanese: "転送を準備中…");
        Translate(
            key: "exchange.saved",
            english: "Added to history.",
            russian: "Текст добавлен в историю.",
            german: "Zum Verlauf hinzugefügt.",
            french: "Ajouté à l’historique.",
            chinese: "已添加到历史记录。",
            japanese: "履歴に追加しました。");
        Translate(
            key: "exchange.duplicate",
            english: "This text is already in history or Trash. Nothing changed.",
            russian: "Такой текст уже есть в истории или корзине. Ничего не изменилось.",
            german: "Text bereits im Verlauf oder Papierkorb. Keine Änderung.",
            french: "Texte déjà présent dans l’historique ou la corbeille. Aucun changement.",
            chinese: "该文本已在历史记录或回收站中。未做更改。",
            japanese: "履歴またはゴミ箱にあるため変更しませんでした。");
        Translate(
            key: "exchange.full",
            english: "History is full. Free a slot or increase the limit.",
            russian: "История заполнена. Освободите место или увеличьте лимит.",
            german: "Verlauf voll. Platz schaffen oder Limit erhöhen.",
            french: "Historique plein. Libérez de la place ou augmentez la limite.",
            chinese: "历史记录已满。请腾出空间或提高上限。",
            japanese: "履歴がいっぱいです。空きを作るか上限を増やしてください。");
        Translate(
            key: "exchange.blocked",
            english: "Check monitoring, privacy pause and history storage before importing.",
            russian: "Проверьте, включены ли наблюдение и запись истории, снята ли пауза.",
            german: "Überwachung, Pause und Verlaufsspeicher prüfen.",
            french: "Vérifiez la surveillance, la pause et le stockage de l’historique.",
            chinese: "请检查监控、暂停状态和历史存储。",
            japanese: "監視、停止状態、履歴の保存先を確認してください。");
        Translate(
            key: "exchange.expired",
            english: "This transfer has expired or the device clocks differ. Ask for a new one.",
            russian: "Срок передачи истёк или часы устройств расходятся. Запросите новый текст.",
            german: "Übertragung abgelaufen oder Uhren abweichend. Neue Übertragung anfordern.",
            french: "Transfert expiré ou horloges décalées. Demandez un nouvel envoi.",
            chinese: "传输已过期或设备时间不一致。请重新发送。",
            japanese: "期限が切れたか時計がずれています。再送を依頼してください。");
        Translate(
            key: "exchange.pending",
            english: "Save unconfirmed. Check history before trying again.",
            russian: "Запись не подтверждена. Перед повтором проверьте историю.",
            german: "Speichern unbestätigt. Zuerst Verlauf prüfen.",
            french: "Enregistrement non confirmé. Vérifiez d’abord l’historique.",
            chinese: "保存未确认。重试前请检查历史记录。",
            japanese: "保存を確認できません。再試行の前に履歴を確認してください。");
        Translate(
            key: "exchange.uncertain",
            english: "Delivery unconfirmed. Check with the recipient or server before sending again.",
            russian: "Доставка не подтверждена. Перед повтором проверьте у получателя или на сервере.",
            german: "Zustellung unbestätigt. Vor erneutem Senden beim Empfänger oder Server prüfen.",
            french: "Envoi non confirmé. Vérifiez la réception ou le serveur avant de renvoyer.",
            chinese: "未确认送达。重发前请联系接收方或检查服务器。",
            japanese: "配信未確認です。再送する前に受信側またはサーバーを確認してください。");
        Translate(
            key: "exchange.invalid",
            english: "Wrong password or damaged transfer. Try the password again.",
            russian: "Неверный пароль или файл повреждён. Попробуйте ввести пароль ещё раз.",
            german: "Falsches Passwort oder beschädigte Datei. Passwort erneut eingeben.",
            french: "Mot de passe incorrect ou fichier endommagé. Réessayez.",
            chinese: "密码错误或文件损坏。请重新输入密码。",
            japanese: "パスワードが違うかファイルが壊れています。再入力してください。");
        Translate(
            key: "exchange.stopped",
            english: "Transfer stopped.",
            russian: "Передача остановлена.",
            german: "Übertragung gestoppt.",
            french: "Transfert arrêté.",
            chinese: "传输已停止。",
            japanese: "転送を停止しました。");
        Translate(
            key: "exchange.timeout",
            english: "The connection timed out. Start a new transfer.",
            russian: "Время подключения истекло. Начните заново.",
            german: "Verbindungszeit abgelaufen. Neu starten.",
            french: "Délai de connexion dépassé. Recommencez.",
            chinese: "连接超时。请重新传输。",
            japanese: "接続がタイムアウトしました。やり直してください。");
        Translate(
            key: "exchange.fields",
            english: "Check the code, address, file extension and sign-in details.",
            russian: "Проверьте код, адрес, расширение файла и данные для входа.",
            german: "Code, Adresse, Dateiendung und Anmeldedaten prüfen.",
            french: "Vérifiez le code, l’adresse, l’extension et les identifiants.",
            chinese: "请检查代码、地址、扩展名和登录信息。",
            japanese: "コード、アドレス、拡張子、ログイン情報を確認してください。");
        Translate(
            key: "exchange.failed",
            english: "Transfer failed. Check access and the destination.",
            russian: "Передача не удалась. Проверьте доступ и место назначения.",
            german: "Übertragung fehlgeschlagen. Zugriff und Ziel prüfen.",
            french: "Échec du transfert. Vérifiez l’accès et la destination.",
            chinese: "传输失败。请检查权限和目标。",
            japanese: "転送できません。アクセス権と保存先を確認してください。");
        Translate(
            key: "exchange.unsupported",
            english: "Encryption unavailable on this device.",
            russian: "Шифрование на устройстве недоступно.",
            german: "Verschlüsselung hier nicht verfügbar.",
            french: "Chiffrement indisponible sur cet appareil.",
            chinese: "此设备不支持加密。",
            japanese: "この端末では暗号化を利用できません。");
        Translate(
            key: "exchange.separate",
            english: "Use a different password for this text and your server.",
            russian: "Пароль для текста должен отличаться от пароля сервера.",
            german: "Für den Text ein anderes Passwort als für den Server verwenden.",
            french: "Utilisez un mot de passe différent de celui du serveur.",
            chinese: "请使用不同于服务器密码的文本密码。",
            japanese: "サーバーとは別のパスワードを使用してください。");
        Translate(
            key: "exchange.fileSaved",
            english: "Encrypted file saved. Send it to the recipient.",
            russian: "Файл зашифрован и сохранён. Передайте его получателю.",
            german: "Datei verschlüsselt und gespeichert. Jetzt weitergeben.",
            french: "Fichier chiffré enregistré. Transmettez-le au destinataire.",
            chinese: "已保存加密文件。请发送给接收方。",
            japanese: "暗号化ファイルを保存しました。相手に渡してください。");
        Translate(
            key: "exchange.sent",
            english: "The device received the encrypted text. Import is a separate step.",
            russian: "Устройство получило зашифрованный текст. Импорт нужно подтвердить отдельно.",
            german: "Verschlüsselter Text empfangen. Import separat bestätigen.",
            french: "Texte chiffré reçu. L’import reste à confirmer.",
            chinese: "设备已收到加密文本。仍需确认导入。",
            japanese: "暗号化テキストを受信しました。取り込みは別途確認します。");
        Translate(
            key: "exchange.declined",
            english: "Transfer declined.",
            russian: "Передача отклонена.",
            german: "Übertragung abgelehnt.",
            french: "Transfert refusé.",
            chinese: "已拒绝传输。",
            japanese: "転送を拒否しました。");
        Translate(
            key: "exchange.uploaded",
            english: "Encrypted file created. The recipient needs this folder and code.",
            russian: "Файл создан. Получателю понадобятся адрес папки и код.",
            german: "Datei erstellt. Empfänger braucht Ordneradresse und Code.",
            french: "Fichier créé. Communiquez l’adresse du dossier et le code.",
            chinese: "文件已创建。请告知接收方文件夹地址和代码。",
            japanese: "ファイルを作成しました。相手にフォルダーのアドレスとコードを伝えてください。");
        Translate(
            key: "exchange.review",
            english: "Check the text before adding it. Closing discards this preview.",
            russian: "Проверьте текст перед добавлением. При закрытии просмотр сбросится.",
            german: "Vor dem Hinzufügen prüfen. Schließen verwirft die Vorschau.",
            french: "Vérifiez le texte avant l’ajout. Fermer efface cet aperçu.",
            chinese: "请确认文本。关闭将丢弃预览。",
            japanese: "追加前に確認してください。閉じるとプレビューを破棄します。");
        Translate(
            key: "exchange.remote",
            english: "WebDAV file code",
            russian: "Код файла WebDAV",
            german: "WebDAV-Dateicode",
            french: "Code du fichier WebDAV",
            chinese: "WebDAV 文件代码",
            japanese: "WebDAV ファイルコード");
        Translate(
            key: "exchange.invite",
            english: "Pairing code · valid for two minutes",
            russian: "Код подключения на две минуты",
            german: "Kopplungscode · zwei Minuten gültig",
            french: "Code de jumelage valide deux minutes",
            chinese: "配对码 · 两分钟内有效",
            japanese: "ペアリングコード・2分間有効");
        Translate(
            key: "exchange.peer",
            english: "Device {0} connected. Check its address before sending.",
            russian: "Подключилось устройство {0}. Проверьте адрес перед отправкой.",
            german: "Gerät {0} verbunden. Vor dem Senden Adresse prüfen.",
            french: "Appareil {0} connecté. Vérifiez son adresse avant l’envoi.",
            chinese: "设备 {0} 已连接。发送前请核对地址。",
            japanese: "端末 {0} が接続しました。アドレスを確認してから送信してください。");
    }
}
