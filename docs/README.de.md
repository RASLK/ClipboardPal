<div align="center">

# ClipboardPal

**Zwischenablage-Verlauf, der nicht im Weg steht — für Windows, macOS und Linux.**

Avalonia und .NET 10 · Texterkennung offline · eine einzige eigenständige Programmdatei

[English](../README.md) · [Русский](./README.ru.md) · Deutsch · [Français](./README.fr.md) · [中文](./README.zh.md) · [日本語](./README.ja.md)

</div>

![Das ClipboardPal-Panel](./screenshots/panel-effects.gif)

Ein Tastendruck, und das Panel fährt über das ein, woran Sie gerade arbeiten. Wählen Sie eine Karte
mit der Maus, mit den Pfeiltasten oder — bei gehaltenen Hotkey-Modifikatoren — mit einer Ziffer:
Der Clip wird direkt in die Anwendung eingefügt, aus der Sie kamen, und das Panel verschwindet.

---

## Neues in 2.1

Wählen Sie nach der Bereichsauswahl mit **Alt+1…4** zwischen Screenshot, Markieren, Text und Aufnahme. Sie können Markierungen verschieben, löschen oder wiederherstellen und die Aufnahme pausieren, fortsetzen oder verwerfen. Bei einer Vollbildaufnahme zeigt der Editor passende Tastenkürzel. In allen zwölf Designs lassen sich Kartendichte und Effekte anpassen.

Mit **Strg/Cmd+K** öffnen Sie die Befehle für die aktuelle Karte oder wechseln die Sammlung. Sie können bis zu 64 KiB Text oder OCR-Text als verschlüsselte Datei, über eine zweiminütige LAN-Kopplung oder über Ihren HTTPS-WebDAV-Server teilen. Prüfen Sie den Inhalt auf dem zweiten Gerät, bevor Sie ihn zum Verlauf hinzufügen. Senden Sie das Passwort getrennt. Es gibt keine automatische Synchronisierung.

![Neues in 2.1](./screenshots/capture-goals.ru.gif)

## Auf einen Blick

| | |
| --- | --- |
| **Drei Bereiche** | Verlauf, Warteschlange und Papierkorb, umschaltbar in der Panel-Kopfzeile. |
| **Warteschlange** | Clips mit **+** vormerken und der Reihe nach einfügen. |
| **Suche über Tastaturlayouts hinweg** | Teilstring, regulärer Ausdruck und layout-unabhängig: `адм` findet `flv` und umgekehrt. |
| **Schnellplätze** | Hotkey-Modifikatoren halten, `1`…`0` drücken, fertig. |
| **Text in Bildern** | Jedes kopierte Bild wird automatisch gelesen, Screenshots sind damit über ihren Inhalt auffindbar. |
| **Bereichs-OCR** | Einen Ausschnitt wählen und genau dessen Text erhalten. |
| **Screenshot-Werkzeug** | Einen Bereich markieren, Bild oder Text kopieren, als PNG, JPEG oder WebP speichern oder eine Animation aufzeichnen. |
| **Bildbetrachter** | Einen Clip in voller Größe öffnen, zoomen, verschieben, woanders speichern. |
| **Sechs Sprachen** | Englisch, Russisch, Deutsch, Französisch, Chinesisch, Japanisch. |
| **Portabel** | `CLIPBOARDPAL_DATA_DIR` setzen, und das ganze Profil zieht mit. |

---

## Installation

Von der Seite [Releases](https://github.com/RASLK/ClipboardPal/releases) herunterladen:

| Betriebssystem | Datei |
| --- | --- |
| Windows 10/11 x64 | `ClipboardPal-<Version>-win64.msi` (Installer) oder `-win64.zip` (portabel) |
| Windows x86 (32 Bit) | `ClipboardPal-<Version>-win32.msi` (Installer) oder `-win32.zip` (portabel) |
| macOS 14+ | `ClipboardPal-<Version>-macos-arm64.dmg` oder `-macos-intel.dmg` |
| Linux x64 | `ClipboardPal-<Version>-linux-x64.AppImage` oder `-linux-x64.zip` |

Neben jeder Datei liegt eine `.sha256sum`:

```bash
sha256sum -c ClipboardPal-2.2.0-win64.zip.sha256sum
```

Die macOS-Builds sind ad hoc signiert und werden ohne Apple-Notarisierung ausgeliefert.

---

## So funktioniert es

### Das Panel

Wählen Sie eine Karte mit einem Klick auf den Kreis oder den Typ aus, ohne sie einzufügen. Ein Klick auf den Inhalt führt die gewohnte Aktion aus. Das Symbolmenü zeigt den Pausenstatus. Prüfen Sie beim Verkürzen der Aufbewahrungsdauer oder Verkleinern des Verlaufs, wie viele Karten in den Papierkorb verschoben oder endgültig gelöscht werden.

Der Hotkey (Vorgabe **Win/Cmd + Shift + V**) öffnet die Kartenleiste, `Esc` schließt sie. Das Panel lässt sich an jedem Bildschirmrand andocken.

| Taste | Aktion |
| --- | --- |
| `↵` | Ausgewählte Karte einfügen |
| `←` `→` `↑` `↓` | ↑ und ↓ wechseln die Karte. Im Suchtext bewegen ← und → den Cursor. |
| Hotkey-Modifikatoren + `1`…`0` | Karte mit dieser Nummer einfügen |
| `Home` / `End` | Anfang oder Ende des Suchtexts, sonst erste oder letzte Karte. |
| `Strg + Tab` / `Strg + Umschalt + Tab` | Nächster / vorheriger Bereich |
| `Strg/Cmd + F` / `F2` | Zur Suche wechseln / ausgewählte Karte umbenennen |
| `Strg/Cmd + K` | Befehlspalette mit den verfügbaren Aktionen öffnen |
| `Strg/Cmd + Z` | Die letzte Verschiebung in den Papierkorb rückgängig machen, solange der Hinweis sichtbar ist. Beim Bearbeiten von Text hat das Eingabefeld Vorrang. |
| `Strg/Cmd + L` | Zur nächsten Panelansicht wechseln |
| `Strg/Cmd + J` / `Strg/Cmd + P` | Karte zur Hauptwarteschlange hinzufügen oder daraus entfernen / anheften oder lösen |
| `Umschalt + ↵` / `Strg/Cmd + ↵` | Als reinen Text einfügen / ausgewählte Karte kopieren |
| `Alt + ↑` / `Alt + ↓` / `Alt + Home` | In der Warteschlange eine sichtbare Position nach oben, nach unten oder an die erste sichtbare Position verschieben |
| `Strg/Cmd + Klick` oder `Strg/Cmd + Leertaste` | Karte zum Zusammenführen markieren oder die Markierung aufheben |
| `Strg/Cmd + E` | Entwurf mit ausgewähltem oder per OCR erkanntem Text öffnen |
| `Strg/Cmd + D` / `Strg/Cmd + T` | Zwei markierte Karten vergleichen / Textvorlagen öffnen |
| `Strg + Umschalt + P` | Verlauf für 15 Minuten pausieren oder fortsetzen |
| Text tippen | Suche |
| `Esc` | Umbenennen abbrechen oder Markierungen aufheben, dann Panel schließen |

Im [Menü **…**](./screenshots/panel-menu.ru.png) finden Sie die Panelansicht, Listen und Vorlagen sowie Aktionen für die ausgewählte Karte. Einfügen und Kopieren sind direkt erreichbar. Beim Leeren der Hauptwarteschlange bleiben die Karten im Verlauf.

In neuen Profilen werden Karten standardmäßig sofort gelöscht. Deaktivieren Sie in den Einstellungen unter **Verlauf & Datenschutz** die Option **Papierkorb überspringen**. Dann haben Sie nach dem Verschieben sechs Sekunden Zeit für [Rückgängig](./screenshots/panel-undo.ru.png). Neuere Kopien und nachträgliche Änderungen an der Warteschlange bleiben erhalten. Bei einem Duplikat oder einem vollen Verlauf bleibt die betroffene Karte im Papierkorb.

[Prüfen Sie die Anzahl](./screenshots/panel-clear.ru.png), bevor Sie mehrere Karten endgültig löschen. Im Verlauf und im Infobereich betrifft die Aktion alle verfügbaren, nicht angehefteten Verlaufskarten, auch außerhalb der Suchergebnisse. Der Papierkorb wird separat geleert. Bei Änderungen öffnen Sie die Bestätigung erneut. Die Beispiele zeigen die russische Oberfläche.

`Strg/Cmd + L` wechselt zwischen **Karten**, **Kompakte Zeilen** und **Geteilte Vorschau**.
Unter **… → Panelansicht** können Sie die Ansicht direkt auswählen. ClipboardPal merkt sich die Auswahl.

Die Suche und das Filtermenü lassen sich getrennt zurücksetzen. Das Menü grenzt nach Typ, Quellanwendung,
angehefteten Karten und Datum ein. Bei ausgeschaltetem `.*` können Sie auch direkt im Suchfeld suchen,
etwa mit `type:image Rechnung`, `type:link` oder `type:text`.

Die Suche hebt sichtbare Treffer in Karten, kompakten Zeilen und in der geteilten Vorschau hervor, bis zu 16 Textstellen pro Feld. Bei einem regulären Ausdruck wird der erste Treffer hervorgehoben, sofern er sichtbar ist und mindestens ein Zeichen umfasst. Hat er die Länge null, bleibt der Text ohne Hervorhebung. Deaktivieren Sie **Treffer hervorheben** unter **Einstellungen → Kopieren & Einfügen → Suche**, um dieselben Suchergebnisse in derselben Reihenfolge ohne Hervorhebung anzuzeigen.

Aktivieren Sie **Suchkorrekturen vorschlagen** in den Sucheinstellungen. Wenn die Suche nach einem einzelnen Wort mit 4–32 Buchstaben keine Treffer ergibt, kann die aktuelle Ansicht einen Vorschlag liefern. Wählen Sie zum Beispiel für `Proejkt` die Schaltfläche **Nach „Projekt“ suchen?**. Nur das Wort wird ersetzt. Die Suche behält die Filter bei, fügt keinen Text ein und ändert die Reihenfolge der Warteschlange nicht. Vorschläge werden lokal ermittelt und sind standardmäßig sowie bei regulären Ausdrücken deaktiviert.

Öffnen Sie **Intelligente Sammlungen** im Filtermenü oder in der Befehlspalette.
Mit **Aktuelle Suche speichern** geben Sie der Suche und ihren Filtern einen Namen.
Beim Anwenden sucht ClipboardPal erneut nach passenden Karten. Löschen entfernt nur die Regel.

Markieren Sie Ausschnitte in der gewünschten Reihenfolge und öffnen Sie mit **T** in der Symbolleiste
oder `Strg/Cmd + E` den Entwurf. Wählen Sie ein Trennzeichen und nutzen Sie **Aktionen** mit 19
Textoperationen, etwa JSON formatieren oder komprimieren, Zeilen in ein JSON-Array oder SQL `IN`
umwandeln und Tracking-Parameter aus Links entfernen. Der Entwurf schlägt zum Inhalt passende
Aktionen vor. Die zuletzt angewandte Aktion lässt sich rückgängig machen. Erst **Kopieren**
überträgt den Entwurf in die Zwischenablage.

Mit zwei markierten Karten vergleicht `Strg/Cmd + D` die Texte in Markierungsreihenfolge, Zeile für
Zeile oder nach JSON-Struktur. `Strg/Cmd + T` öffnet **Textvorlagen**. Verwenden Sie `{{name}}` für
ein Eingabefeld, `{{date}}` und `{{time}}` für das lokale Datum und die Uhrzeit und `{{clip}}` für den
Text der ausgewählten Karte. Prüfen Sie die Vorschau und kopieren Sie das Ergebnis bei Bedarf.

Im Menü **…** stehen für die laufende Sitzung Pausen von 5, 15, 30 oder 60 Minuten zur Auswahl.
Über das Tray-Menü können Sie ebenfalls für 15 Minuten pausieren oder den Verlauf fortsetzen.
In den Panel-Einstellungen wählen Sie den Monitor unter dem Mauszeiger oder den Hauptbildschirm.
Unter **Darstellung** lässt sich die Öffnungsanimation abschalten.

Solange die Modifikatoren gehalten werden, tragen die Karten Nummern — Sie drücken genau die
Ziffer, die Sie sehen.

Wählen Sie eine Karte und öffnen Sie unter **Filter** die **Sammlungen**. Fügen Sie die Karte einer neuen oder vorhandenen Sammlung hinzu. **Öffnen** zeigt die Karten in der Reihenfolge des Verlaufs. Klicken Sie zum Verlassen auf den Namen. Das Entfernen aus einer Sammlung belässt die Karte im Verlauf. Die normale Aufbewahrungsfrist gilt weiterhin.

Wählen Sie eine Karte im Verlauf und öffnen Sie **Filter → Benannte Warteschlangen** oder suchen Sie **Benannte Warteschlangen** in der Befehlspalette (`Strg/Cmd + K`). Aktivieren Sie beim Anlegen einer Warteschlange **Ausgewählte Karte hinzufügen**. Wählen Sie bei einer bestehenden Warteschlange **Karte ans Ende stellen**. Klicken Sie auf **Öffnen**, um die Warteschlange anzuzeigen. Mit `Alt + ↑` oder `Alt + ↓` (Option auf dem Mac) verschieben Sie sichtbare Karten. ClipboardPal merkt sich die gewählte Warteschlange beim Ausblenden des Panels. Ein Klick auf ihren Namen in der Kopfzeile führt zur Hauptwarteschlange zurück. Mit **+** oder `Strg/Cmd + J` fügen Sie Karten zur Hauptwarteschlange hinzu.

Ist **Nach dem Einfügen aus der Warteschlange entfernen** aktiviert, entfernt ClipboardPal die Karte erst, nachdem es das Einfügeereignis an die Zielanwendung gesendet hat. Bei einem Speicherkonflikt bleibt die neuere Version erhalten. Der Einfügevorgang wird dabei nicht wiederholt. Klicken Sie auf **Warteschlange prüfen** und kontrollieren Sie die Reihenfolge.

**Feld für Feld einfügen…** — Setzen Sie den Cursor in das erste Feld und öffnen Sie das Panel. Auf der aktuellen Seite der Hauptwarteschlange oder einer benannten Warteschlange müssen mindestens zwei gespeicherte Textkarten stehen. Blenden Sie Bilder mit dem Textfilter aus. Starten Sie den Befehl über die Optionen oder die Befehlspalette (`Ctrl/Cmd+K`). Die Reihenfolge bleibt ab jetzt gleich.

Prüfen Sie die Vorschau und drücken Sie `Enter` oder klicken Sie auf **Einfügen**. Wechseln Sie zum nächsten Feld im selben Fenster, öffnen Sie das Panel erneut und bestätigen Sie jedes Feld einzeln. Bei langen Texten zeigt die Vorschau den Anfang. Eingefügt wird der gesamte Text. `Esc` beendet die Folge. Pro Schritt haben Sie zwei Minuten. Wenn Fenster oder Eingabe nicht überprüft werden können, nutzen Sie die normale Kopierfunktion. Prüfen Sie vor einem erneuten Versuch das Zielfeld.

Die Textwerkzeuge wandeln UTF-8 in Base64 und zurück, extrahieren Dateinamen und übergeordnete Ordner und konvertieren absolute Pfade und Datei-URLs, ohne Dateien zu öffnen. Prüfen Sie den Entwurf. Die Zwischenablage akzeptiert hier keine Nullzeichen, da sonst Text abgeschnitten werden könnte.

### Texterkennung

Bilder werden beim Erfassen gelesen, und der Text landet im Suchindex: Ein Screenshot einer
Rechnung ist über den aufgedruckten Betrag auffindbar.

![Einstellungen zur Erkennung](./screenshots/settings-recognition.png)

**Engines prüfen** zeigt, welche OCR-Engines auf diesem Rechner verfügbar sind.

| Betriebssystem | Reihenfolge |
| --- | --- |
| macOS Apple Silicon | Apple Vision → mitgeliefertes PP-OCRv5 (macOS 14+) |
| macOS Intel | Apple Vision |
| Windows x64 | mitgeliefertes PP-OCRv5 → Windows.Media.Ocr |
| Windows x86 | Windows.Media.Ocr mit installiertem OCR-Sprachpaket |
| Linux | mitgeliefertes PP-OCRv5 |

Das mitgelieferte PP-OCRv5-Modell liest lateinische und kyrillische Schrift, steckt in der
Programmdatei und arbeitet offline — nichts wird installiert, nichts heruntergeladen. Etwas
funktioniert nicht? Fragen Sie die Anwendung:

```bash
ClipboardPal --ocr-doctor              # welche Engines bereit sind
ClipboardPal --ocr-doctor bild.png     # und was jede davon aus einer Datei liest
```

Die Schaltfläche **OCR** auf einer Bildkarte öffnet die Bereichsauswahl: Rahmen ziehen, Griffe
anpassen, mit dem Rad zoomen. Der erkannte Text landet in der Zwischenablage und als eigene Karte
im Verlauf.

Die Lupe vergrößert den eingefrorenen Bildschirm ohne eine neue Aufnahme. In der OCR-Vorschau können Sie Text, Code, Spalten und Zahlen lokal prüfen und die Formatierung vor dem Kopieren übernehmen.

Im Screenshot-Editor öffnen Sie über den Stift neben **Text kopieren** die Aktion **Text prüfen**.
Prüfen Sie den Ausschnitt und bearbeiten Sie den erkannten Text. Beim Kopieren wird das Ergebnis
auch im Verlauf gespeichert. Schließen verwirft den OCR-Entwurf.

### Rückmeldung ohne Lärm

Nach der Texterkennung oder dem Speichern eines Screenshots erscheint kurz ein Symbol im aktuellen Design. Bei einem Fehler sehen Sie ein Kreuz mit einer Erklärung.

<div align="center">
  <img src="./screenshots/flash-winter.png" alt="Bestätigung" width="116">
</div>

### Ein Bild richtig ansehen

150 Pixel Kartenbreite reichen, um einen Screenshot zu erkennen, nicht um ihn zu lesen. Die
Augen-Schaltfläche öffnet die Vollansicht: Rad zum Zoomen, Ziehen zum Verschieben, Doppelklick
wechselt zwischen Einpassen und 100 %. Mit der Stecknadel bleibt das Bild im Vordergrund.

![Bildbetrachter](./screenshots/image-viewer.png)

### Zwei Bilder vergleichen

Markieren Sie zwei Bildkarten der Reihe nach mit Strg/Cmd + Klick oder Strg/Cmd + Leertaste. Drücken Sie **Enter** oder wählen Sie **Bilder vergleichen** in der Befehlspalette. Beide Ansichten lassen sich gemeinsam mit dem Mausrad oder +/− zoomen und durch Ziehen verschieben. **F** passt die Bilder ein, **Esc** schließt das Fenster.

Bei gleicher Größe markiert die **Differenzkarte** Änderungen gelb. Ein Ring zeigt auf der verkleinerten Karte die erste Änderung. Gezählt werden die Originalpixel einschließlich transparenter Pixel. Bei verschiedenen Größen sehen Sie beide Bilder ohne Zählung. Unterstützt werden gespeicherte, nicht animierte PNGs mit bis zu 8 Bit pro Kanal. OCR ist optional. Liegt für beide Bilder Text vor, vergleicht Strg/Cmd + D den Text und Strg/Cmd + E öffnet den Entwurf. Die Zwischenablage bleibt unverändert.

### Bildschirmbereich aufnehmen

Scheitert das Speichern eines Bildes oder die Texterkennung, können Sie es mit demselben Bild erneut versuchen. Nach dem Abbruch der Dateiauswahl oder einem Schreibfehler können Sie eine fertige Aufnahme erneut speichern, ein anderes Ziel wählen oder die Aufnahme verwerfen. Beim Beenden von ClipboardPal wird die temporäre Datei entfernt.

Im aktuellen Quellstand öffnet **Cmd+Shift+7** unter macOS oder **Ctrl+Shift+7** unter Windows und Linux den Editor. Ziehen Sie einen Bereich auf. Die Werkzeugschaltflächen sind beschriftet. Lassen Sie den Mauszeiger 0,8 Sekunden auf einem Werkzeug ruhen, um daneben eine Vorschau zu sehen. Bei Auswahl mit der Tabulatortaste erscheint sie sofort.

Den voreingestellten Zeitpunkt wählen Sie unter **Screenshots & Aufnahme**. Im Editor können Sie direkt umschalten.

- **Bei Aufruf** verwendet das erste verfügbare Bild nach dem Tastenkürzel.
- **Beim Bestätigen** erfasst den Bildschirm erst beim Speichern, Kopieren oder Drücken von **Esc**.
- **Jetzt einfrieren** hält das aktuelle Bild im Editor fest.

**Letzter Bereich** übernimmt, wenn verfügbar, den zuvor bestätigten Rahmen für eine neue Aufnahme.
Im Werkzeug **Auswahl** verschieben Sie den Rahmen mit **Bereich anpassen** oder den Pfeiltasten.
Mit `Umschalt` und den Pfeiltasten ändern Sie seine Größe an der rechten unteren Ecke.

Wählen Sie zuerst einen Bereich und klicken Sie dann auf **Bildserie**. Die Erfassung beginnt erst mit diesem Klick. Sie dauert höchstens fünf Sekunden, mit etwa einem Bild alle 350 ms und höchstens 15 PNG-Bildern bei insgesamt bis zu 80 MiB. Sehr kurze Vorgänge können zwischen zwei Bildern liegen. Mit dem Screenshot-Kürzel oder über das Menü im Infobereich können Sie die Serie früher beenden. Danach erscheint automatisch ein Schieberegler zur Bildauswahl. Solange Sie ein Bild aus der Serie verwenden, bleibt der Rahmen an derselben Stelle und behält seine Größe. Wechseln Sie zu einer anderen Bildquelle, um den Rahmen wieder anzupassen.

Öffnen Sie neben dem Schieberegler den **Filmstreifen**. **Bild verwenden** übernimmt das gewählte Einzelbild in den Editor. Für einen Ausschnitt wählen Sie auf zwei verschiedenen Bildern **Hier beginnen** und **Hier enden**. Beide Bilder sind enthalten. Speichern Sie als GIF, WebP oder mit lokal eingerichtetem FFmpeg als MP4. ClipboardPal merkt sich das Format und übernimmt die Markierungen für jedes Bild ohne erneute Bildschirmaufnahme. Esc bricht den Export ab oder schließt den Filmstreifen, ohne etwas zu kopieren. [Filmstreifen ansehen](./screenshots/burst-strip.ru.png).

Klicken Sie neben dem OCR-Stift auf das Symbol mit zwei Rahmen, um **Text aus Bereichen** zu öffnen. Zeichnen Sie bis zu acht Rahmen oder fügen Sie mit der Leertaste einen Rahmen im Bild hinzu. Die Pfeiltasten verschieben ihn, Umschalt + Pfeiltasten ändern die Größe. Mit Alt beträgt die Schrittweite zehn Pixel. Wählen Sie **Text erkennen**, ordnen Sie die Zeilen und wählen Sie ein Trennzeichen. **Text zusammenfügen** öffnet den Entwurf. Bei einem neuen Versuch bleiben fertige Zeilen erhalten. Über **Nach Bereichen** können Sie Text nach der Vorschau an einen Entwurf anhängen oder ihn ersetzen. Erst **Kopieren** schreibt das Ergebnis in die Zwischenablage. [Bereichsauswahl ansehen](./screenshots/ocr-regions.ru.png).

Sind die Bilder für einen Clip zu groß, wählen Sie ein Einzelbild oder nehmen Sie einen kleineren Bereich auf. Bei einer bildschirmfüllenden 6K-Aufnahme können Sie ein Bild im Filmstreifen auswählen. Verwenden Sie bei 8K den Schieberegler im Editor. Wenn Markierungen über den Fensterrand hinausragen, stellen Sie die Fenstergröße wieder her, damit alle abgedeckten Bereiche verdeckt bleiben.

- **Esc** schließt zuerst ein geöffnetes Werkzeugmenü. Bei einer gültigen Auswahl kopiert **Esc** das Bild mit Markierungen als PNG in die Zwischenablage und fügt es dem Verlauf hinzu. Ohne Auswahl bricht **Esc** ab.
- Den Ordner wählen Sie beim ersten Speichern einer Datei. Danach speichert **Speichern** automatisch dort. Sie können den Ordner auch in den Einstellungen festlegen oder **Beim Speichern nachfragen** wählen. Das Menü neben **Speichern** ändert Format und Qualität für einen einzelnen Screenshot. Mit **Speichern unter…** wählen Sie für diesen Screenshot einen anderen Speicherort.
- Das Menü neben **Aufnehmen** stellt das **Zeitlimit** und das Format ein. Die Aufnahme erfasst den gewählten Bereich des aktuellen Live-Bildschirms auch dann, wenn im Editor ein Standbild zu sehen ist. Sie läuft ohne Ton mit wahlweise 5, 10 oder 15 Bildern pro Sekunde und dauert 2 bis 30 Sekunden, standardmäßig fünf Sekunden. Zur Wahl stehen animiertes WebP, GIF mit bis zu 256 Farben und bei eingerichtetem FFmpeg auch MP4. Der Editor merkt sich die letzte Formatwahl. Dauer und Qualität in diesem Menü gelten nur für diese Aufnahme. Drücken Sie das Screenshot-Kürzel erneut, um vorzeitig zu stoppen und zu speichern. Im Infobereich lässt sich die Aufnahme verwerfen.
- Wählen Sie im Aufnahmemenü **In 3 s**, um die Aufnahme mit drei Sekunden Vorlauf zu starten.

Für MP4 setzen Sie `CLIPBOARDPAL_FFMPEG` vor dem Start auf den absoluten Pfad zu einer lokalen
FFmpeg-Programmdatei mit `libx264`. Installieren Sie FFmpeg separat. MP4 verwendet H.264 und
ist auch bei Qualität 100 verlustbehaftet. Bei ungerader Breite wird rechts eine Pixelspalte
ergänzt, bei ungerader Höhe unten eine Pixelzeile. Schlägt die MP4-Aufnahme fehl, meldet
ClipboardPal den Fehler und beendet den Versuch. Für eine neue Aufnahme als GIF oder WebP
wählen Sie das Format ausdrücklich aus.

[Werkzeuge in Aktion (russische Oberfläche)](./screenshots/editor-motion.ru.webp) · [Bild aus einer Serie wählen (russische Oberfläche)](./screenshots/editor-recent.ru.png)

![Screenshots und Aufnahme](./screenshots/settings-capture.png)

Nach der Auswahl können Sie das Seitenverhältnis oder die genaue Größe festlegen. Esc verwirft die noch nicht angewendete Größe. Standbilder verwenden Bildpixel, Live-Aufnahmen unter macOS Punkte und unter Windows und Linux Bildschirmpixel. Fehlt nach fünf Sekunden die Bestätigung, prüfen Sie zuerst die Zwischenablage. Der OCR-Entwurf bleibt sichtbar und lässt sich schließen.

### Einstellungen

Die Suche umfasst alle acht Bereiche. Unter **Darstellung** stehen neben dem Systemdesign und den hellen und dunklen Varianten auch **Abenddämmerung**, **Neujahr**, Graphit, Nordisch, Polarlicht, Wald, Papier, Mitternacht und Herbst zur Wahl.

Mit **Speichereffekt** testen Sie die Animation, ohne eine Datei anzulegen. Im [Neujahrsdesign](./screenshots/winter-motion.ru.webp) fallen Schneeflocken zwischen Lichterketten und Christbaumkugeln. Eine Schneeflocke bestätigt das Speichern. **Bewegung reduzieren** zeigt die Motive ohne Animation.

![Neujahr](./screenshots/settings-new-year.png)

---

## Kommandozeile

| Schalter | Wirkung |
| --- | --- |
| `--show-panel` | Mit geöffnetem Panel starten |
| `--settings` | Mit geöffnetem Einstellungsfenster starten |
| `--screenshot` | Das Screenshot-Werkzeug starten |
| `--status` | Status der laufenden Instanz für dieses Profil abfragen, ohne ClipboardPal zu starten |
| `--ocr-doctor [Datei]` | Engine-Diagnose ausgeben und beenden |

Wenn eine vorhandene settings.json nicht lesbar ist oder ein neueres Schema verwendet, bleiben Verlauf und Überwachung inaktiv. Öffnen Sie den Hinweis im Infobereich oder verwenden Sie `--status`. Prüfen Sie Datei, Berechtigungen und App-Version, bevor Sie ClipboardPal neu starten. Bewahren Sie das Original auf, bis die Kopie geprüft wurde.

Läuft das Profil bereits, übergibt ein weiterer Aufruf mit `--show-panel`, `--settings` oder
`--screenshot` die Aktion an die laufende Instanz. Ein Aufruf ohne Schalter meldet, dass sie bereits läuft.

| Variable | Wirkung |
| --- | --- |
| `CLIPBOARDPAL_DATA_DIR` | Wo Verlauf, Einstellungen und Bilder liegen — USB-Stick, Testprofil, zweite Instanz |
| `CLIPBOARDPAL_FFMPEG` | Absoluter Pfad zu einem lokalen FFmpeg mit `libx264` für MP4-Aufnahmen |

---

## Ihre Daten

Verlauf und OCR bleiben auf dem Rechner. Für die Suche nach Updates und deren Download
verbindet sich die Anwendung mit GitHub. Bei aktivierten Linkvorschauen ruft sie kopierte URLs ab.
Unter **Einstellungen → Allgemein → ClipboardPal-Diagnose** können Sie Tastenkürzel,
Reaktionszeiten und OCR prüfen sowie einen Bericht mit zusammengefassten Messwerten speichern.

```
%LocalAppData%/ClipboardPal/                  (Windows)
~/Library/Application Support/ClipboardPal/   (macOS)
~/.local/share/ClipboardPal/                  (Linux)
  history.json      Clips in einem dokumentierten, vorwärtskompatiblen Format
  settings.json     alles, was das Einstellungsfenster bearbeitet
  saved-searches.json  Regeln der intelligenten Sammlungen dieses Profils
  images/           erfasste Bilder
  backups/          Kopien vor einer riskanten Neuschreibung
```

Ein Update behält den Datenpfad bei. Kann der Verlauf nicht gelesen werden, pausiert die Anwendung
das Speichern. Unter **Verlauf & Datenschutz** können Sie die letzte lesbare Kopie wiederherstellen,
sofern eine vorliegt. Das beschädigte Original wird in `backups/` archiviert. Beim vollständigen
Löschen des Verlaufs wird die Wiederherstellungskopie entfernt. Archive beschädigter Dateien
bleiben erhalten. Unter macOS wird als vertraulich markierter Inhalt unabhängig von der Liste der
ausgeschlossenen Apps übersprungen.

Unter **Verlauf & Datenschutz → Ausgeschlossene Apps** können Sie Anwendungen vom Verlauf ausnehmen.
Unter macOS berücksichtigt ClipboardPal die Quellenangabe in der Zwischenablage und den Wechsel der
aktiven Anwendung. Bei aktiven Ausschlüssen überspringt es uneindeutige Kopien beim Wechsel. Schreibt
eine Hintergrundanwendung ohne Quellenangabe, kann die aktive Anwendung als Quelle erscheinen.

Unter Linux erfordert die Quellenerkennung eine lokale X11-Sitzung mit XFixes und XRes 1.2. Bei aktiven Ausschlüssen werden externe Kopien ohne nachweisbare Quelle übersprungen, auch unter Wayland.

Unter Linux erfordert das automatische Einfügen ein verifiziertes X11-Fenster. Unter Wayland oder bei unbekanntem Ziel fügen Sie den Inhalt manuell im gewünschten Fenster ein. Der Eintrag bleibt in der Warteschlange.

Unter **Verlauf & Datenschutz → Lokaler Speicherbedarf** zeigt **Speicherbedarf ermitteln** die
Größe von Verlauf, gespeicherten PNGs, Wiederherstellungskopie und Verlaufsarchiven getrennt an.

Prüfen Sie vor dem Löschen [die Anzahl der Karten](./screenshots/history-clear.ru.png) im Verlauf, im Papierkorb und mit fehlender PNG-Datei. Angeheftete Karten und die Hauptwarteschlange sind in der Summe enthalten. Öffnen Sie die Vorschau bei einer Änderung erneut. Die Wiederherstellungskopie wird ebenfalls gelöscht. Die Systemzwischenablage, exportierte Dateien und Archive beschädigter Verläufe bleiben erhalten.

Unter **Sicherung des Verlaufs** erstellen Sie wahlweise eine passwortgeschützte oder unverschlüsselte
`.clipboardpal`-Datei mit dem gespeicherten Verlauf einschließlich Papierkorb, OCR-Texten,
der Hauptwarteschlange und benannten Warteschlangen samt Kartenreihenfolge, manuellen Sammlungen und zugehörigen PNGs. Einstellungen, Textvorlagen und intelligente Sammlungen
sind nicht Teil des Archivs.
**In neuem Profil wiederherstellen…** legt ein separates Profil mit ausgeschalteter
Zwischenablageüberwachung an. Wiederhergestellte Einträge im Papierkorb bleiben ab dem ersten
Öffnen 30 Tage erhalten. Setzen Sie beim Start `CLIPBOARDPAL_DATA_DIR` auf den nach der
Wiederherstellung angezeigten vollständigen Pfad zum neuen Profil.

---

## Aus dem Quellcode bauen

Benötigt das [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/RASLK/ClipboardPal.git
cd ClipboardPal
dotnet run --project src/ClipboardPal.App -c Release
```

Eine Veröffentlichung mit Laufzeitbezeichner erzeugt eine eigenständige, größenoptimierte
Programmdatei. PP-OCRv5 ist für die in der OCR-Tabelle aufgeführten Architekturen enthalten.

```bash
dotnet publish src/ClipboardPal.App -c Release -r win-x64   -o publish/win-x64
dotnet publish src/ClipboardPal.App -c Release -r osx-arm64 -o publish/osx-arm64
dotnet publish src/ClipboardPal.App -c Release -r linux-x64 -o publish/linux-x64
```

Führen Sie `dotnet test ClipboardPal.sln -c Release` im Stammverzeichnis aus. `dotnet run` in `src/ClipboardPal.App` startet die App im Hintergrund. Mit `dotnet run -- --show-panel` öffnet sich die Leiste sofort.

| Workflow | Artefakte |
| --- | --- |
| `windows-pack.yml` | `.msi`, `.zip`, `.sha256sum` |
| `macos-pack.yml` | `.dmg`, `.sha256sum` |
| `linux-pack.yml` | `.AppImage`, `.zip`, `.sha256sum` |
| `ci.yml` | prüft Pull Requests, baut für Windows, Linux und macOS und speichert die Test-Builds 7 Tage lang |
| `release-branch.yml` | prüft, ob der Commit in `main` enthalten ist. Für neue Releases zählt die höhere Version aus Projektversion und nächster Patch-Version |
| `release.yml` | veröffentlicht nach den Prüfungen ein Release für ein Tag der Form `vX.Y.Z`. Ein manueller Start auf einem Branch erstellt nur die Pakete |
| `release-publish.yml` | prüft den Commit, acht Pakete und die SHA-256-Dateien vor und nach der Veröffentlichung |

---

## Architektur

[Abhängigkeiten und Bildaufnahme](./ARCHITECTURE.md) · [Leitfaden für die Entwicklung](../AGENTS.md)

```
src/
  ClipboardPal.Core/    Modelle, View-Modelle, Speicher, Plattformverträge
  ClipboardPal.App/     Avalonia-Oberfläche und Plattformimplementierungen
```

`ClipboardPal.Core` kennt Avalonia nicht; alles Plattformabhängige liegt hinter einem Vertrag
(`IClipboardWatcher`, `IGlobalHotkeyService`, `IPasteService`, `IOcrService`, `IFeedbackOverlay`, …)
und ist unter `App/Platform/` implementiert.

| Schicht | Wahl |
| --- | --- |
| Oberfläche | Avalonia 11 mit FluentTheme, kompilierte Bindings |
| Laufzeit | .NET 10 |
| MVVM | CommunityToolkit.Mvvm-Generatoren, partielle Eigenschaften |
| Hotkeys und Zeiger | SharpHook (libuiohook) |
| OCR | Apple Vision / Windows.Media.Ocr / PP-OCRv5 auf ONNX Runtime |
| Serialisierung | System.Text.Json-Quellgenerierung |

---

## Lizenz

Siehe die Lizenzdatei im Repository, sofern vorhanden; andernfalls liegen alle Rechte beim Autor.
