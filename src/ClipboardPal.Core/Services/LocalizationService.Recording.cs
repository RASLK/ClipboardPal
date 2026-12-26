namespace ClipboardPal.Core.Services;

public sealed partial class LocalizationService
{
    /// <summary>Registers the recording source, rate presets, codec status and playback controls.</summary>
    private static void AddRecordingTranslations()
    {
        Translate(
            key: "shot.record.source",
            english: "Live selection · Up to {0} fps · No audio",
            russian: "Область экрана · До {0} кадр/с · Без звука",
            german: "Live-Auswahl · Bis zu {0} Bilder/s · Ohne Ton",
            french: "Zone en direct · Jusqu’à {0} i/s · Sans son",
            chinese: "实时选区 · 最高 {0} 帧/秒 · 无声",
            japanese: "選択範囲のライブ映像 · 最大 {0} fps · 音声なし");
        Translate(
            key: "shot.record.rate",
            english: "Frame rate",
            russian: "Частота кадров",
            german: "Bildrate",
            french: "Fréquence d’images",
            chinese: "帧率",
            japanese: "フレームレート");
        Translate(
            key: "shot.record.rate.compact",
            english: "5 fps · Compact",
            russian: "5 кадр/с · Компактная",
            german: "5 B/s · Kompakt",
            french: "5 i/s · Compacte",
            chinese: "5 帧/秒 · 紧凑",
            japanese: "5 fps · 軽量");
        Translate(
            key: "shot.record.rate.standard",
            english: "10 fps · Standard",
            russian: "10 кадр/с · Обычная",
            german: "10 B/s · Standard",
            french: "10 i/s · Standard",
            chinese: "10 帧/秒 · 标准",
            japanese: "10 fps · 標準");
        Translate(
            key: "shot.record.rate.smooth",
            english: "15 fps · Smooth",
            russian: "15 кадр/с · Плавная",
            german: "15 B/s · Flüssig",
            french: "15 i/s · Fluide",
            chinese: "15 帧/秒 · 流畅",
            japanese: "15 fps · なめらか");
        Translate(
            key: "shot.record.codec.configured",
            english: "MP4 · Local FFmpeg configured",
            russian: "MP4 · Локальный FFmpeg настроен",
            german: "MP4 · Lokales FFmpeg eingerichtet",
            french: "MP4 · FFmpeg local configuré",
            chinese: "MP4 · 已配置本地 FFmpeg",
            japanese: "MP4 · ローカル FFmpeg を設定済み");
        Translate(
            key: "shot.record.codec.unconfigured",
            english: "MP4 · FFmpeg required",
            russian: "MP4 · Нужен FFmpeg",
            german: "MP4 · FFmpeg erforderlich",
            french: "MP4 · FFmpeg requis",
            chinese: "MP4 · 需要 FFmpeg",
            japanese: "MP4 · FFmpeg が必要");
        Translate(
            key: "shot.record.destination.once",
            english: "Choose where to save this clip",
            russian: "Выбрать место для этой записи",
            german: "Speicherort für diesen Clip wählen",
            french: "Choisir où enregistrer ce clip",
            chinese: "选择此片段的保存位置",
            japanese: "この動画の保存先を選ぶ");
        Translate(
            key: "shot.record.pause",
            english: "Pause recording",
            russian: "Приостановить запись",
            german: "Aufnahme pausieren",
            french: "Mettre l’enregistrement en pause",
            chinese: "暂停录制",
            japanese: "録画を一時停止");
        Translate(
            key: "shot.record.resume",
            english: "Resume recording",
            russian: "Продолжить запись",
            german: "Aufnahme fortsetzen",
            french: "Reprendre l’enregistrement",
            chinese: "继续录制",
            japanese: "録画を再開");
        Translate(
            key: "shot.record.paused",
            english: "Paused",
            russian: "Пауза",
            german: "Pausiert",
            french: "En pause",
            chinese: "已暂停",
            japanese: "一時停止中");
        Translate(
            key: "shot.record.keys",
            english: "Pause or resume {0} · Stop {1} · Discard {2}",
            russian: "Пауза или продолжение {0} · Стоп {1} · Отмена {2}",
            german: "Pause oder Fortsetzen {0} · Stopp {1} · Verwerfen {2}",
            french: "Pause ou reprise {0} · Arrêt {1} · Annulation {2}",
            chinese: "暂停或继续 {0} · 停止 {1} · 放弃 {2}",
            japanese: "一時停止または再開 {0} · 停止 {1} · 破棄 {2}");
        Translate(
            key: "shot.record.keys.fn",
            english: "Hold Fn if the top row uses media keys.",
            russian: "Удерживайте Fn, если верхний ряд управляет звуком и воспроизведением.",
            german: "Bei Medientasten in der oberen Reihe zusätzlich Fn halten.",
            french: "Maintenez Fn si la rangée du haut contrôle les fonctions multimédias.",
            chinese: "如果顶行是媒体键，请同时按住 Fn。",
            japanese: "上段がメディアキーの場合は Fn も押してください。");
        Translate(
            key: "shot.record.controlsRequired",
            english: "Global shortcuts are unavailable. Select a smaller area to leave room for recording controls.",
            russian: "Глобальные клавиши недоступны. Уменьшите область, чтобы оставить место для кнопок записи.",
            german: "Globale Tastenkürzel sind nicht verfügbar. Verkleinern Sie den Bereich, damit Platz für die Aufnahmebedienung bleibt.",
            french: "Les raccourcis globaux sont indisponibles. Réduisez la zone pour laisser de la place aux commandes.",
            chinese: "全局快捷键不可用。请缩小选区，为录制控件留出空间。",
            japanese: "グローバルショートカットが使えません。範囲を縮小して録画操作のスペースを確保してください。");
        Translate(
            key: "shot.record.privateWindow",
            english: "Minimize or close the other ClipboardPal window, then try again.",
            russian: "Сверните или закройте другое окно ClipboardPal и повторите попытку.",
            german: "Minimieren oder schließen Sie das andere ClipboardPal-Fenster, und versuchen Sie es erneut.",
            french: "Réduisez ou fermez l’autre fenêtre de ClipboardPal, puis réessayez.",
            chinese: "请最小化或关闭另一个 ClipboardPal 窗口，然后重试。",
            japanese: "ClipboardPal の別のウィンドウを最小化するか閉じてから、もう一度お試しください。");
    }
}
