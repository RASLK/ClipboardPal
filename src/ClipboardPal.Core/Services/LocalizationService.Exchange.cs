namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Describes deliberate single-clip transfers and their local outcomes in every UI language.</summary>
    private static void AddExchangeTranslations()
    {
        Translate("exchange.changeSource", "Choose another transfer", "Выбрать другую передачу", "Andere Übertragung wählen",
            "Choisir un autre transfert", "选择其他传输", "別の転送を選ぶ");
        Translate("exchange.copyCode", "Copy code", "Скопировать код", "Code kopieren", "Copier le code", "复制代码", "コードをコピー");
        Translate("exchange.copied", "Code copied", "Код скопирован", "Code kopiert", "Code copié", "代码已复制", "コピーしました");
        Translate("exchange.copyUnconfirmed", "Copy unconfirmed · Retry", "Копирование не подтверждено · Повторить",
            "Kopie unbestätigt · Wiederholen", "Copie non confirmée · Réessayer", "复制未确认 · 重试", "コピーを確認できません · 再試行");
        Translate("exchange.send", "Share selected text…", "Отправить выбранный текст…", "Ausgewählten Text teilen…",
            "Partager le texte sélectionné…", "分享所选文本…", "選択したテキストを送信…");
        Translate("exchange.receive", "Receive text…", "Получить текст…", "Text empfangen…",
            "Recevoir du texte…", "接收文本…", "テキストを受信…");
        Translate("exchange.out", "Share text", "Отправить текст",
            "Text teilen", "Partager du texte",
            "分享文本", "テキストを送信");
        Translate("exchange.in", "Receive text", "Получить текст",
            "Text empfangen", "Recevoir du texte",
            "接收文本", "テキストを受信");
        Translate("exchange.privacy", "One encrypted text. Receive within seven days. Share the password separately.", "Один текст под паролем. На приём есть 7 дней. Передайте пароль отдельно.",
            "Ein Text mit Passwort. Sieben Tage zum Empfang. Passwort getrennt senden.", "Un texte protégé pendant le transfert. Réception sous sept jours. Envoyez le mot de passe séparément.",
            "仅传输一条加密文本，七天内可接收。请单独发送密码。", "暗号化したテキストを1件、7日以内に受信できます。パスワードは別に伝えてください。");
        Translate("exchange.preview", "Text only · no automatic paste", "Только текст, без автовставки",
            "Nur Text · kein automatisches Einfügen", "Texte seul, sans collage automatique",
            "仅文本，不会自动粘贴", "テキストのみ・自動ペーストなし");
        Translate("exchange.route", "Transfer method", "Способ передачи",
            "Übertragungsweg", "Mode de transfert",
            "传输方式", "転送方法");
        Translate("exchange.file", "Encrypted file", "Защищённый файл",
            "Verschlüsselte Datei", "Fichier chiffré",
            "加密文件", "暗号化ファイル");
        Translate("exchange.lan", "Nearby device · local network", "Устройство в локальной сети",
            "Gerät im lokalen Netzwerk", "Appareil du réseau local",
            "局域网设备", "ローカルネットワークの端末");
        Translate("exchange.server", "My server · WebDAV", "Свой сервер · WebDAV",
            "Eigener Server · WebDAV", "Mon serveur · WebDAV",
            "自己的服务器 · WebDAV", "自分のサーバー · WebDAV");
        Translate("exchange.interface", "This device’s address", "Адрес этого устройства",
            "Adresse dieses Geräts", "Adresse de cet appareil",
            "本机地址", "この端末のアドレス");
        Translate("exchange.code", "Transfer code", "Код передачи",
            "Übertragungscode", "Code de transfert",
            "传输码", "転送コード");
        Translate("exchange.folder", "HTTPS address of the WebDAV folder", "HTTPS-адрес папки WebDAV",
            "HTTPS-Adresse des WebDAV-Ordners", "Adresse HTTPS du dossier WebDAV",
            "WebDAV 文件夹的 HTTPS 地址", "WebDAV フォルダーの HTTPS アドレス");
        Translate("exchange.user", "Server login", "Логин сервера",
            "Anmeldename", "Identifiant du serveur",
            "服务器用户名", "サーバーのユーザー名");
        Translate("exchange.secret", "App password", "Пароль приложения",
            "App-Passwort", "Mot de passe d’application",
            "应用密码", "アプリパスワード");
        Translate("exchange.allow", "Allow this device", "Разрешить этому устройству",
            "Dieses Gerät zulassen", "Autoriser cet appareil",
            "允许此设备", "この端末を許可");
        Translate("exchange.lanOut", "Choose a private network. Give the other device your code, then confirm its address.", "Выберите сеть. Передайте код другому устройству и подтвердите его адрес.",
            "Privates Netz wählen, Code weitergeben und Adresse des anderen Geräts bestätigen.", "Choisissez un réseau privé. Transmettez le code et confirmez l’adresse de l’autre appareil.",
            "选择专用网络。将代码发送到另一台设备，再确认其地址。", "プライベートネットワークを選択し、コードを相手に伝えてアドレスを確認します。");
        Translate("exchange.lanIn", "Enter the sender’s two-minute code on the same local network.", "В той же сети введите код отправителя. Он действует две минуты.",
            "Im selben Netz den zwei Minuten gültigen Code des Absenders eingeben.", "Sur le même réseau, saisissez le code valable deux minutes.",
            "请在同一局域网输入发送方的代码，有效期两分钟。", "同じネットワークで、送信者の2分間有効なコードを入力します。");
        Translate("exchange.webHint", "Use a trusted folder. Credentials are used once. Remove the encrypted file on your server when done.", "Выберите доверенную папку. Доступ не запоминается. После обмена удалите файл на сервере.",
            "Vertrauenswürdigen Ordner nutzen. Zugangsdaten gelten einmal. Datei danach auf dem Server löschen.", "Utilisez un dossier de confiance. Identifiants non enregistrés. Supprimez ensuite le fichier du serveur.",
            "请选择可信文件夹。凭据不会保存。完成后请删除服务器上的文件。", "信頼できるフォルダーを指定します。認証情報は保存しません。転送後にサーバーのファイルを削除してください。");
        Translate("exchange.fileOut", "Save a new .clipshare file. Existing files are kept.", "Сохраните новый файл .clipshare. Существующие файлы останутся на месте.",
            "Neue .clipshare-Datei speichern. Bestehende Dateien bleiben erhalten.", "Enregistrez un nouveau fichier .clipshare. Les fichiers existants sont conservés.",
            "保存新的 .clipshare 文件。不会覆盖已有文件。", "新しい .clipshare ファイルを保存します。既存のファイルは保持されます。");
        Translate("exchange.fileIn", "Open a .clipshare file and review the text before adding it to history.", "Откройте файл .clipshare и проверьте текст перед добавлением в историю.",
            "Eine .clipshare-Datei öffnen und den Text vor der Übernahme prüfen.", "Ouvrez un fichier .clipshare et vérifiez le texte avant l’ajout.",
            "打开 .clipshare 文件，查看文本后再添加到历史记录。", ".clipshare ファイルを開き、内容を確認してから履歴に追加します。");
        Translate("exchange.noNetwork", "No private IPv4 address. Connect to a local network and choose this method again.", "Нет частного IPv4-адреса. Подключитесь к сети и выберите способ заново.",
            "Keine private IPv4-Adresse. Mit einem lokalen Netz verbinden und erneut auswählen.", "Aucune adresse IPv4 privée. Connectez-vous au réseau local et réessayez.",
            "没有专用 IPv4 地址。请连接局域网后重新选择。", "プライベート IPv4 アドレスがありません。接続して再選択してください。");
        Translate("exchange.import", "Add to history", "Добавить в историю",
            "Zum Verlauf hinzufügen", "Ajouter à l’historique",
            "添加到历史记录", "履歴に追加");
        Translate("exchange.encrypt", "Set password and send…", "Задать пароль и отправить…",
            "Passwort festlegen und senden…", "Définir un mot de passe et envoyer…",
            "设置密码并发送…", "パスワードを設定して送信…");
        Translate("exchange.fetch", "Open for review…", "Открыть для просмотра…",
            "Zur Prüfung öffnen…", "Ouvrir pour vérifier…",
            "打开并预览…", "開いて確認…");
        Translate("exchange.working", "Preparing transfer…", "Подготовка передачи…",
            "Übertragung wird vorbereitet…", "Préparation du transfert…",
            "正在准备传输…", "転送を準備中…");
        Translate("exchange.saved", "Added to history.", "Текст добавлен в историю.",
            "Zum Verlauf hinzugefügt.", "Ajouté à l’historique.",
            "已添加到历史记录。", "履歴に追加しました。");
        Translate("exchange.duplicate", "This text is already in history or Trash. Nothing changed.", "Такой текст уже есть в истории или корзине. Ничего не изменилось.",
            "Text bereits im Verlauf oder Papierkorb. Keine Änderung.", "Texte déjà présent dans l’historique ou la corbeille. Aucun changement.",
            "该文本已在历史记录或回收站中。未做更改。", "履歴またはゴミ箱にあるため変更しませんでした。");
        Translate("exchange.full", "History is full. Free a slot or increase the limit.", "История заполнена. Освободите место или увеличьте лимит.",
            "Verlauf voll. Platz schaffen oder Limit erhöhen.", "Historique plein. Libérez de la place ou augmentez la limite.",
            "历史记录已满。请腾出空间或提高上限。", "履歴がいっぱいです。空きを作るか上限を増やしてください。");
        Translate("exchange.blocked", "Check monitoring, privacy pause and history storage before importing.", "Проверьте, включены ли наблюдение и запись истории, снята ли пауза.",
            "Überwachung, Pause und Verlaufsspeicher prüfen.", "Vérifiez la surveillance, la pause et le stockage de l’historique.",
            "请检查监控、暂停状态和历史存储。", "監視、停止状態、履歴の保存先を確認してください。");
        Translate("exchange.expired", "This transfer has expired or the device clocks differ. Ask for a new one.", "Срок передачи истёк или часы устройств расходятся. Запросите новый текст.",
            "Übertragung abgelaufen oder Uhren abweichend. Neue Übertragung anfordern.", "Transfert expiré ou horloges décalées. Demandez un nouvel envoi.",
            "传输已过期或设备时间不一致。请重新发送。", "期限が切れたか時計がずれています。再送を依頼してください。");
        Translate("exchange.pending", "Save unconfirmed. Check history before trying again.", "Запись не подтверждена. Перед повтором проверьте историю.",
            "Speichern unbestätigt. Zuerst Verlauf prüfen.", "Enregistrement non confirmé. Vérifiez d’abord l’historique.",
            "保存未确认。重试前请检查历史记录。", "保存を確認できません。再試行の前に履歴を確認してください。");
        Translate("exchange.uncertain", "Delivery unconfirmed. Check with the recipient or server before sending again.", "Доставка не подтверждена. Перед повтором проверьте у получателя или на сервере.",
            "Zustellung unbestätigt. Vor erneutem Senden beim Empfänger oder Server prüfen.", "Envoi non confirmé. Vérifiez la réception ou le serveur avant de renvoyer.",
            "未确认送达。重发前请联系接收方或检查服务器。", "配信未確認です。再送する前に受信側またはサーバーを確認してください。");
        Translate("exchange.invalid", "Wrong password or damaged transfer. Try the password again.", "Неверный пароль или файл повреждён. Попробуйте ввести пароль ещё раз.",
            "Falsches Passwort oder beschädigte Datei. Passwort erneut eingeben.", "Mot de passe incorrect ou fichier endommagé. Réessayez.",
            "密码错误或文件损坏。请重新输入密码。", "パスワードが違うかファイルが壊れています。再入力してください。");
        Translate("exchange.stopped", "Transfer stopped.", "Передача остановлена.",
            "Übertragung gestoppt.", "Transfert arrêté.",
            "传输已停止。", "転送を停止しました。");
        Translate("exchange.timeout", "The connection timed out. Start a new transfer.", "Время подключения истекло. Начните заново.",
            "Verbindungszeit abgelaufen. Neu starten.", "Délai de connexion dépassé. Recommencez.",
            "连接超时。请重新传输。", "接続がタイムアウトしました。やり直してください。");
        Translate("exchange.fields", "Check the code, address, file extension and sign-in details.", "Проверьте код, адрес, расширение файла и данные для входа.",
            "Code, Adresse, Dateiendung und Anmeldedaten prüfen.", "Vérifiez le code, l’adresse, l’extension et les identifiants.",
            "请检查代码、地址、扩展名和登录信息。", "コード、アドレス、拡張子、ログイン情報を確認してください。");
        Translate("exchange.failed", "Transfer failed. Check access and the destination.", "Передача не удалась. Проверьте доступ и место назначения.",
            "Übertragung fehlgeschlagen. Zugriff und Ziel prüfen.", "Échec du transfert. Vérifiez l’accès et la destination.",
            "传输失败。请检查权限和目标。", "転送できません。アクセス権と保存先を確認してください。");
        Translate("exchange.unsupported", "Encryption unavailable on this device.", "Шифрование на устройстве недоступно.",
            "Verschlüsselung hier nicht verfügbar.", "Chiffrement indisponible sur cet appareil.",
            "此设备不支持加密。", "この端末では暗号化を利用できません。");
        Translate("exchange.separate", "Use a different password for this text and your server.", "Пароль для текста должен отличаться от пароля сервера.",
            "Für den Text ein anderes Passwort als für den Server verwenden.", "Utilisez un mot de passe différent de celui du serveur.",
            "请使用不同于服务器密码的文本密码。", "サーバーとは別のパスワードを使用してください。");
        Translate("exchange.fileSaved", "Encrypted file saved. Send it to the recipient.", "Файл зашифрован и сохранён. Передайте его получателю.",
            "Datei verschlüsselt und gespeichert. Jetzt weitergeben.", "Fichier chiffré enregistré. Transmettez-le au destinataire.",
            "已保存加密文件。请发送给接收方。", "暗号化ファイルを保存しました。相手に渡してください。");
        Translate("exchange.sent", "The device received the encrypted text. Import is a separate step.", "Устройство получило зашифрованный текст. Импорт нужно подтвердить отдельно.",
            "Verschlüsselter Text empfangen. Import separat bestätigen.", "Texte chiffré reçu. L’import reste à confirmer.",
            "设备已收到加密文本。仍需确认导入。", "暗号化テキストを受信しました。取り込みは別途確認します。");
        Translate("exchange.declined", "Transfer declined.", "Передача отклонена.",
            "Übertragung abgelehnt.", "Transfert refusé.",
            "已拒绝传输。", "転送を拒否しました。");
        Translate("exchange.uploaded", "Encrypted file created. The recipient needs this folder and code.", "Файл создан. Получателю понадобятся адрес папки и код.",
            "Datei erstellt. Empfänger braucht Ordneradresse und Code.", "Fichier créé. Communiquez l’adresse du dossier et le code.",
            "文件已创建。请告知接收方文件夹地址和代码。", "ファイルを作成しました。相手にフォルダーのアドレスとコードを伝えてください。");
        Translate("exchange.review", "Check the text before adding it. Closing discards this preview.", "Проверьте текст перед добавлением. При закрытии просмотр сбросится.",
            "Vor dem Hinzufügen prüfen. Schließen verwirft die Vorschau.", "Vérifiez le texte avant l’ajout. Fermer efface cet aperçu.",
            "请确认文本。关闭将丢弃预览。", "追加前に確認してください。閉じるとプレビューを破棄します。");
        Translate("exchange.remote", "WebDAV file code", "Код файла WebDAV",
            "WebDAV-Dateicode", "Code du fichier WebDAV",
            "WebDAV 文件代码", "WebDAV ファイルコード");
        Translate("exchange.invite", "Pairing code · valid for two minutes", "Код подключения на две минуты",
            "Kopplungscode · zwei Minuten gültig", "Code de jumelage valide deux minutes",
            "配对码 · 两分钟内有效", "ペアリングコード・2分間有効");
        Translate("exchange.peer", "Device {0} connected. Check its address before sending.", "Подключилось устройство {0}. Проверьте адрес перед отправкой.",
            "Gerät {0} verbunden. Vor dem Senden Adresse prüfen.", "Appareil {0} connecté. Vérifiez son adresse avant l’envoi.",
            "设备 {0} 已连接。发送前请核对地址。", "端末 {0} が接続しました。アドレスを確認してから送信してください。");
    }
}
