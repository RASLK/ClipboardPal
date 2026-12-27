<div align="center">

# ClipboardPal

**Clipboard history that stays out of the way — for Windows, macOS and Linux.**

Built with Avalonia and .NET 10 · offline text recognition · one self-contained executable

English · [Русский](./docs/README.ru.md) · [Deutsch](./docs/README.de.md) · [Français](./docs/README.fr.md) · [中文](./docs/README.zh.md) · [日本語](./docs/README.ja.md)

</div>

![The ClipboardPal panel](./docs/screenshots/panel-effects.gif)

Press the hotkey and the panel slides in over whatever you are working in. Pick a card with the
mouse, with the arrow keys, or by holding the hotkey modifiers and pressing a digit — the clip is
pasted straight into the app you came from, and the panel disappears.

---

## Highlights

[Panel design and acceptance criteria (Russian)](./docs/PANEL-GOALS.ru.md) · [2.1 release goals](./docs/RELEASE-GOALS.ru.md) · [Capture and recording](#capture-a-still-or-record-a-region) · [Transfer one clip](#transfer-one-clip) · [Backup and recovery](#back-up-or-restore-history)

| | |
| --- | --- |
| **Three spaces** | History, Queue and Trash, switched from the panel header. |
| **Queue** | Stage clips with **+**, then paste them one after another in order. |
| **Search that survives typos of layout** | Substring, regex, and layout-independent search — typing `адм` finds `flv` and the other way round. |
| **Quick slots** | Hold the hotkey modifiers, press `1`…`0`, done. |
| **Text in pictures** | Every copied image is read automatically, so screenshots are searchable by their contents. |
| **Region OCR** | Pick a region of any picture and get just that text. |
| **Screenshot tool** | Annotate a region, copy its text or image, save a PNG, JPEG or WebP, or record a short animation or video. |
| **Image viewer** | Open a clip full size, zoom, pan, save it elsewhere. |
| **Six languages** | English, Russian, German, French, Chinese, Japanese. |
| **Portable** | Point `CLIPBOARDPAL_DATA_DIR` anywhere and the whole profile follows. |

---

## Install

Download from [Releases](https://github.com/RASLK/ClipboardPal/releases).

| OS | Asset |
| --- | --- |
| Windows 10/11 | `ClipboardPal-<version>-win64.msi` or `-win32.msi` (installer), `-win64.zip` or `-win32.zip` (portable) |
| macOS 14+ | `ClipboardPal-<version>-macos-arm64.dmg` or `-macos-intel.dmg` |
| Linux x64 | `ClipboardPal-<version>-linux-x64.AppImage` or `-linux-x64.zip` |

Every asset ships with a `.sha256sum` next to it:

```bash
sha256sum -c ClipboardPal-2.2.0-win64.zip.sha256sum
```

The macOS 14 baseline follows the [runtime requirements](https://learn.microsoft.com/en-us/dotnet/core/install/macos) and the bundled Apple Silicon OCR library. Older systems may still start the app and use Apple Vision. macOS builds use an ad hoc signature and currently ship without Apple notarization.

---

## How it works

### The panel

Click the circle, icon or type label in a card header to select it without pasting. Click the body to use your configured action. Code snippets use a fixed-width preview and short hexadecimal colors have a swatch. Copying keeps the original text.

The wide panel offers a draft or an image viewer, a queue toggle and the primary action. Copy appears when space permits. In Trash the primary action restores the selected clip. On a narrow panel use the compact Paste or Restore button. **Ctrl/Cmd+K** opens the full list of actions. After queuing a clip, use the arrows to select another and **Enter** to paste.

Press **Ctrl/Cmd+K** on a card to see actions for its text or OCR result. A suggested transformation opens an editable draft. Review it before copying. The palette also switches between history, manual collections and queues. Switching back restores that workspace’s search during the session. Resetting filters inside a collection keeps you in that collection.

Filter by application, type, pinned status and date. Ctrl+Tab switches spaces and F2 edits a title.
Hold Ctrl or Cmd and click to mark clips in order, then use **T** or Ctrl/Cmd+E to edit and combine them.
Press Ctrl+Shift+P inside the panel to pause capture for 15 minutes or resume. The **…** menu also
offers pauses of 5, 30 and 60 minutes. The general settings include local diagnostics and report export.

Press **Win/Cmd + Shift + V** by default to open the panel and `Esc` to close it. Choose any screen edge in the panel settings.

| Key | Action |
| --- | --- |
| `↵` | Paste the selected card |
| `Shift+Enter` | Paste plain text or recognized text from an image. An image without text stays on screen. |
| `Ctrl/Cmd+Enter` | Copy without pasting |
| `Ctrl/Cmd+L` | Cycle between cards, compact rows and split preview. |
| `Ctrl/Cmd+K` | Search commands by label or gesture. Use ↑ / ↓, Enter or Esc. |
| `Ctrl/Cmd+Z` | Undo the last move to Trash while the notice is visible. When editing text, the editor takes priority. |
| `Ctrl/Cmd+F` | Edit the query with ← / →, Home and End |
| `Ctrl/Cmd+J` / `Ctrl/Cmd+P` | Toggle main queue membership / pinning |
| `Alt+↑` / `Alt+↓` / `Alt+Home` | Move up, down or to the front of the visible queue. On a Mac use Option. |
| `Ctrl/Cmd+Space` / `Ctrl/Cmd+D` | Mark clips in order / compare exactly two marked texts |
| `Ctrl/Cmd+T` | Fill a local template |
| `↑` `↓` | Move between cards even while searching |
| `←` `→` | Move the caret in a query. With an empty search outside edit mode, move between cards. |
| hotkey modifiers + `1`…`0` | Paste that numbered card |
| `Home` / `End` | Start / end of a query. With an empty search outside edit mode, first / last card. |
| type anything | Search |
| `Esc` | Close |

Open the [**…** menu](./docs/screenshots/panel-menu.ru.png) for view options, lists and templates, or actions on the selected card. Paste and Copy are on the first level. Clearing the main queue only removes its staging.

The tray shows the panel shortcut and whether you can pause or resume clipboard monitoring. If monitoring or clipboard access is off, the tray action opens Settings. A temporary pause ends automatically.

Under **History & privacy**, edit the history limit or retention period and choose **Review and apply…**. If the change affects existing cards, check how many will move to Trash or be permanently deleted. Pinned cards are protected. A change to history during confirmation can require another review. If missing images prevent an accurate count, restore the files and reopen ClipboardPal before shortening retention.

New profiles delete cards immediately by default. To enable Trash, open **Settings → History & privacy** and turn off **Skip trash**. You can then choose [Undo](./docs/screenshots/panel-undo.ru.png) within six seconds of a move. Newer copies keep their slots. Cards that would exceed the history limit or duplicate a newer copy stay in Trash. Undo respects subsequent edits to the queue.

For permanent bulk deletion, [review the count](./docs/screenshots/panel-clear.ru.png) before confirming. The history and tray commands include all available unpinned cards, even outside the current search. Empty Trash targets only the available cards in Trash. A changed target requires a fresh confirmation. The examples show the Russian interface.

Holding the hotkey modifiers while the panel is open puts a number on each card, so the digit you
need is the one you can see.

Each space keeps its own query and filters during a panel session. Reopening clears the queries. **Remember card position** also keeps filters. Queue moves preserve the positions of hidden clips.

Combine `type:image app:"Preview" ocr:"project notes"` or `type:link pinned:true after:2026-01-01`. Use `before:2026-02-01` for an upper bound. Dates exclude the specified day. All conditions must match. `type:text` excludes links. Start a literal query with a backslash, as in `\type:link`. Regex mode uses the original query.

Open **Filters → Smart collections** or search the command palette to save a named rule. It keeps the current space, query and matching options in `saved-searches.json`. This file can contain sensitive search terms. Opening a rule shows the matching clips in the current history. Deleting the rule leaves the clips untouched.

Choose **Options → Panel view** to switch layouts. The panel remembers the view. In split preview use the eye button to inspect a clip without pasting. If a global shortcut is already assigned, use the menu or the command palette.

Search highlights visible matches in cards, compact rows and split preview, up to 16 ranges per field. With a regular expression, the first match is highlighted if it is visible and has nonzero length. A zero-length first match leaves the text unmarked. Turn off **Highlight matches** under **Settings → Copy & paste → Search** to show the same results in the same order without highlighting.

Enable **Suggest typo corrections** in the search settings to get help with one misspelled word of 4–32 letters. If there are no matches, the panel can suggest a word from the current view. For example, choose **Search for “release”?** after entering `relaese`. This changes just the word and repeats the search. Your filters stay in place, no text is pasted and queue order stays intact. Suggestions are local, off by default and unavailable in regex mode.

[Compact rows](./docs/screenshots/panel-rows.ru.png) · [Image preview](./docs/screenshots/panel-preview-image.ru.png) · [Command palette with sample clips](./docs/screenshots/commands.ru.png)

Select a card and open **Filters → Collections**. Create a list and check **Add selected card**, or add the card to an existing list. **Open** shows the collection in history order. Search within it or click the collection name to leave. Removing a card from this view keeps it in history. Normal history retention still applies. [Collections in a compact panel](./docs/screenshots/collections-compact.en.png).

Select a card in History and open **Filters → Named queues** or find **Named queues** in the command palette (`Ctrl/Cmd+K`). In **New queue**, check **Add selected card**. For an existing queue, select it and click **Add card to end**. Click **Open** to see the queue. Use `Alt+↑` or `Alt+↓` (Option on Mac) to reorder visible cards. The choice of queue survives hiding the panel. Click its name in the header to return to the main queue. Use **+** or `Ctrl/Cmd+J` to add a card to the main queue.

With **Remove from queue after paste** enabled, ClipboardPal removes the card from its queue only after sending the paste event to the target application. If saving the updated order conflicts with another change, use **Review queue** and check the order. ClipboardPal preserves the newer version and does not repeat the paste.

### Fill several fields from a queue

Focus the first field in the destination window and open ClipboardPal. In the main queue or a named queue, leave at least two saved text cards on the current page. Use the Text filter to exclude images. Choose **Paste field by field…** from the options menu or the command palette (`Ctrl/Cmd+K`). The order is fixed when you start.

Check the preview and press `Enter` or click **Paste**. Move to the next field in the same window, reopen the panel and confirm again. Long previews show only the beginning and send the full text. Scroll with `Page Up` and `Page Down`. Press `Esc` to stop. Each step expires after two minutes. If input or the destination cannot be verified, use regular copy. If delivery is uncertain, check the field before trying again.

[Example preview](./docs/screenshots/field-paste.ru.png) · [Compact view](./docs/screenshots/field-paste-compact.ru.png)

### Work with text

The draft editor suggests local operations including JSON formatting, removing link tracking parameters, converting timestamps and deduplicating lines. Check the draft, undo a change or explicitly copy the result. Comparing marked texts shows line edits or JSON differences by path. JSON object order is ignored. Array order matters. Each text is limited to 524,288 UTF-16 code units and the view shows up to 200 changes.

Template fields such as `{{project}}` share the same input everywhere they occur. `{{date}}`, `{{time}}` and `{{clip}}` insert the local date, time and selected card text. Only the name and body of a saved template persist in `templates.json`. Treat literal text in a template as persistent data.

Text tools convert UTF-8 to and from Base64, extract file names and parent folders, and convert absolute paths to and from file URLs without opening the file. Check the draft before copying. A NUL character prevents copying because some applications would read only the prefix.

### Text recognition

Pictures are read the moment they are captured — the text goes into the search index, so a
screenshot of a receipt is findable by the amount printed on it.

![Recognition settings](./docs/screenshots/settings-recognition.png)

**Check engines** checks which backends are available. To test recognition itself, pass a sample image to the command below.

| OS | Engine order |
| --- | --- |
| macOS Apple Silicon | Apple Vision → bundled PP-OCRv5 (macOS 14+) |
| macOS Intel | Apple Vision |
| Windows x64 | bundled PP-OCRv5 → Windows.Media.Ocr |
| Windows x86 | Windows.Media.Ocr with an installed OCR language pack |
| Linux | bundled PP-OCRv5 |

On Apple Silicon with both engines available, interactive OCR gives Apple Vision two seconds
to read the selection on its own. If it is still busy, PP-OCRv5 starts on the same image.
The first usable text wins. If both answers are ready, Vision takes priority.
A blank or failed fallback leaves Vision running within its budget.
PP-OCRv5 reads Latin and Cyrillic offline. For other scripts, check the result against the image.
Indexing and the diagnostic command run engines sequentially.

```bash
ClipboardPal --ocr-doctor              # which engines are ready
ClipboardPal --ocr-doctor picture.png  # and what each of them reads from a file
```

The **OCR** badge on an image card opens a region picker: draw a frame, adjust the handles, zoom
with the wheel. The recognized text lands on the clipboard and in history as its own card.

### Telling you what happened, quietly

After region OCR or a screenshot save, a small indicator appears near the action. Its symbol follows the theme. A cross and a short explanation signal a problem. The indicator disappears automatically.

<div align="center">
  <img src="./docs/screenshots/flash-winter.png" alt="Success feedback" width="116">
</div>

### Looking at a picture properly

The eye button opens the full-size viewer. Scroll to zoom, drag to pan, double click to switch
between fit and 100%, or use the pin to keep the picture on top.

![Image viewer](./docs/screenshots/image-viewer.png)

### Compare screenshots

Mark two image cards in order with Ctrl/Cmd+click or Ctrl/Cmd+Space. Press **Enter** or choose **Compare images** in the command palette. You can compare pictures without OCR. Zoom with the wheel or +/− and drag to move both views. Press **F** to fit and **Esc** to close.

For equal dimensions, **Difference map** marks changes in yellow. A ring locates the first change on the reduced map. The count uses the original pixels, including transparent pixels. Different dimensions are shown side by side without a pixel count. Use saved, still PNGs with up to 8 bits per channel. If both images have OCR, Ctrl/Cmd+D compares the text and Ctrl/Cmd+E opens the draft editor. Comparing never replaces your clipboard.

[Side by side](./docs/screenshots/image-comparison.ru.png) · [Difference map](./docs/screenshots/image-comparison-difference.ru.png)

### Capture a still or record a region

![The same selection in Screenshot, Markup, Text and Recording modes](./docs/screenshots/capture-goals.ru.gif)

The toolbar identifies the frame source and destination. The recording summary shows the format, time limit and frame rate before capture starts. Use the image button for a marked PNG or **Ctrl+C** in the focused editor on Windows and Linux. On macOS **⌘C** stays with the foreground application. **Esc** still copies a completed selection with your optional text recognition setting.

After selecting an area, pick **Screenshot**, **Markup**, **Text** or **Recording** with the pointer or **Alt+1…4**. In **Markup → Objects**, click a mark or use Space to select it. Drag or use the arrow keys to move it. Delete removes it and Undo puts it back. If saving fails or the picker closes without a destination, retry on the same captured image. When OCR returns no text, you can retry on those pixels or select regions. To capture a later moment, choose **At confirmation** again.

A finished recording stays available in this session if you cancel the picker or the write fails. Retry the original folder, choose **Save as…** for another location or explicitly discard the recording. Closing the prompt alone keeps the recording available. Quitting ClipboardPal removes the temporary file.

Press **Cmd+Shift+7** on macOS or **Ctrl+Shift+7** on Windows and Linux. Drag to select an area or choose **Full screen**. Rest the pointer on a tool for 0.8 seconds to see an example beside the toolbar. Keyboard focus shows it immediately. Click to keep it active. Drag the dotted handle to move the toolbar. Choose **Select** to move or resize the crop.

| What you want | What to choose |
| --- | --- |
| A menu that might disappear | **At shortcut** uses the first available frame after the panel hides and before the editor opens. |
| A change you are waiting for | **At confirmation** captures when you copy, save or press Esc. **Freeze now** takes a still immediately so you can annotate it before saving. |
| One frame from a short action | Click **Burst** after selecting the area. Start the action while the editor is hidden. Use the slider or arrows to pick one frame. Select a different source to unlock the crop. Resizing or moving it clears the series. |
| An animation or video | Select **Recording → Record** for live pixels with your marks. Open the adjacent options menu to choose 2–30 seconds, GIF, WebP or an optional MP4. Choose a three-second countdown if you need time to prepare. The default is 5 seconds. The editor remembers the last recording format. Duration and quality changes here apply only to this recording. Repeat the shortcut to finish early. Use the tray or the controls outside the selection to stop or discard. |
| An annotated picture on the clipboard | **Copy image** or **Esc** sends a PNG to the clipboard and history. Esc first dismisses an open menu and cancels if the selection is smaller than 4 × 4 logical units. Optional OCR also keeps the text in history. |
| Text on the clipboard | **Copy text** recognizes the selected picture. |
| A file | **Save** asks for a local folder the first time and remembers it after a successful write. The next screenshot or recording uses that folder. The format menu also offers **Save as…** for a single still. |

**Pause** freezes the recording clock. Resume, stop and save, or discard from the indicator or tray. When the indicator would cover the selection, use the shortcuts shown in the editor. Normally **Ctrl+Shift+F8** pauses or resumes and **Ctrl+Shift+F9** discards. Your keyboard may require Fn. The capture shortcut stops and saves. If keyboard control is unavailable, shrink the selection to leave room for the indicator. Losing the only available controls discards the recording. Minimize any other ClipboardPal windows before recording. The editor blocks recording or a burst if another ClipboardPal window is visible.

**Burst** only starts on request after selection. It samples roughly every 350 ms for up to 5 seconds. Repeat the capture shortcut to choose from the completed frames early. The editor holds up to 15 region PNGs and 80 MiB of compressed data in memory. Native capture helpers may use temporary files. Brief events between samples can be missed. No screen history is collected before the shortcut.

Open **Filmstrip** next to the slider. **Use frame** returns the selected still to the editor. For a clip, choose **Start here** and **End here** on two different frames. Both endpoints are included. Save as GIF, WebP or MP4 with a configured local encoder. The last format is remembered. The clip uses the captured frames and the same marks on each one. The screen is never read again. Esc cancels an export or closes the filmstrip without copying. [See the filmstrip](./docs/screenshots/burst-strip.ru.png).

Use the two-box icon next to the OCR pencil for **Text from regions**. Draw up to eight boxes or press Space on the image to add one. Arrows move it, Shift + arrows resize it, and Alt increases the step to ten pixels. Choose **Recognize text**, reorder the rows and choose a separator. Choose **Edit text** on a recognized region to correct its full text beside the image. Enter inserts a line, Ctrl/Cmd+Enter applies the edit and Esc cancels it. The correction stays with that region when you reorder the rows. **Combine text** opens an editable draft. A retry keeps completed rows. From an existing draft, choose **By region** to append or replace text after previewing it. Only **Copy** writes the result. [See the region editor](./docs/screenshots/ocr-regions.ru.png).

Above the recording size limit, choose a still or capture a smaller region for a clip. For a full 6K display the filmstrip supports stills. Use the editor slider for a full 8K display. If the editor no longer fits the marked area, restore its size to keep every covered pixel under the mask.

Set your usual timing, folder, quality, duration and recording format in **Settings → Screenshots & recording**. File exports leave the clipboard untouched. PNG is lossless, JPEG flattens transparency onto white and WebP at 100% is lossless. WebP and GIF animations loop without sound. Choose 5, 10 or 15 fps. The last rate is remembered. The actual capture rate depends on the display and OS. Recordings are limited to 256 MiB and the active time limit plus one minute of wall time. GIF uses up to 256 colors per frame. An ambiguous multi-monitor capture on Wayland may require a single display.

**MP4** requires a local FFmpeg with libx264. Launch with `CLIPBOARDPAL_FFMPEG=/absolute/path/to/ffmpeg dotnet run` from the app directory on macOS or Linux. On Windows set the variable to the full path of the executable before launch. Use the actual FFmpeg binary. It is not bundled. Only MP4 recording starts it. H.264 is silent, uses the selected frame rate and compresses with loss even at 100%. Odd dimensions receive a pixel of padding on the right or bottom. A failed encoder never switches formats silently.

[Screenshot](./docs/screenshots/editor-screenshot.ru.png) · [Edit marks](./docs/screenshots/editor-markup.ru.png) · [Text](./docs/screenshots/editor-text.ru.png) · [Pick a frame](./docs/screenshots/editor-recent.ru.png) · [Recording controls](./docs/screenshots/editor-recording.ru.png) · [Countdown layouts](./docs/screenshots/countdown.ru.png) · [Save confirmation](./docs/screenshots/save-motion.ru.webp) · [Export controls](./docs/screenshots/editor-export.ru.png). These examples use the Russian interface and synthetic content.

![Screenshot and recording preferences](./docs/screenshots/settings-capture.png)

**Last area** reuses the most recently confirmed bounds on the same display during this run. It does not carry over any pixels. Use **Adjust area** or, when the editor has keyboard focus, arrows to move and Shift+arrows to resize at the bottom right. The size is measured in pixels for a frozen source. Live macOS capture uses screen points.

The loupe in the selection toolbar magnifies pixels from a frozen screen. It takes no new pictures. It switches off for live capture, bursts, redactions or an unknown display, and for sources above 16,777,216 pixels or 8,192 pixels per edge.

In OCR review, preview text cleanup, monospaced code, column separation or numeric line trimming. Review changes before applying them. Only **Copy** publishes the result. The modes format the existing text locally. They cannot reconstruct missing digits or layout.

Use the pencil beside **Copy text** to review OCR. Edit the draft against the crop, then confirm. A rejected clipboard write leaves the draft open for another attempt. The recording menu can start immediately or after a three-second countdown. Cancelling during preparation creates no recording.

After selecting a region, use **Adjust area** to fit an aspect ratio or apply an exact width and height. Esc discards a pending size edit. Frozen frames use image pixels. Live capture uses points on macOS and screen pixels on Windows and Linux. If a copy is still unconfirmed after five seconds, check the clipboard before trying again. The OCR review keeps the draft visible and lets you close it. [Precision controls in Russian](./docs/screenshots/precision-selection.ru.png).

### Settings

**Card density** controls the amount of text and spacing. Try Compact for short snippets, Comfortable for everyday use or Spacious for longer text. **Panel effects** adjusts the highlight when you move with the keyboard, add a card to the queue or open its preview. Choose Off, Subtle, Standard or Atmospheric. Standard shows the theme’s artwork where there is room. Atmospheric adds motion to the scene. Motion shortens under load and **Reduce motion** takes priority.

With **New Year** and **Standard** effects, snow falls beside the garland. Add a card to the queue and a snowflake travels above the cards to the Queue tab. In a vertical list, an underline opens inside the tab to keep the first row readable. The lights pause when you switch to another window. On smaller screens the decorations give way to the controls and keyboard shortcuts.

Search across all eight sections in your language. Type a theme name to highlight its tile. Use ↑ and ↓ for matching sections, Enter to focus a result and Esc to clear the search and return. The gallery previews all twelve themes. Click a drawing to try it. [Compare the header, card gallery and panel artwork](./docs/screenshots/panel-theme-art.png). Under **Appearance**, choose System, Light, Dark, [Dusk](./docs/screenshots/settings-dusk.png), New Year, Graphite, Nordic, [Aurora](./docs/screenshots/appearance-aurora.ru.png), Forest, [Paper](./docs/screenshots/appearance-paper.ru.png), Midnight or Autumn. The screenshot shortcut, frame timing, export quality, destination and recording duration share one section.

[Watch card actions](./docs/screenshots/card-actions.ru.webp) to see how the plus becomes a check when you queue a clip. [Watch settings navigation](./docs/screenshots/settings-actions.ru.webp) to see the selected section, switches and menus respond. The selection moves immediately and the text and buttons stay in place. **Reduce motion** shows the final state directly.

Choose **Preview save** to try the effect without capturing the screen or writing a file. In New Year, snow falls over a little cabin under a strand of warm lights. A six-point snowflake turns gently into place after a successful save. [Compare the four confirmation symbols](./docs/screenshots/feedback-themes.png). Light uses a teal check, Dark uses a double check and Dusk uses a star. System follows the desktop’s light or dark appearance.

The panel, [capture toolbar](./docs/screenshots/editor-markup.ru.png) and [tray icon](./docs/screenshots/tray-themes.png) follow the same theme. **Reduce motion** keeps the artwork still and shows the confirmation symbol immediately. [Watch the switch from Dusk to New Year and preview a save in Russian](./docs/screenshots/winter-motion.ru.webp).

![New Year theme in the settings window](./docs/screenshots/settings-new-year.png)

---

## Command line

| Flag | Effect |
| --- | --- |
| `--show-panel` | Start with the panel open |
| `--settings` | Start with the settings window open |
| `--screenshot` | Start the region screenshot tool |
| `--status` | Query the owner of this profile without launching a desktop instance |
| `--ocr-doctor [file]` | Print engine diagnostics and exit |

If an existing settings.json cannot be read or uses a newer schema, ClipboardPal leaves the history closed and monitoring off. Open the tray notice or run `--status`. Check the file, permissions and app version, then restart. Keep the original file until you have a verified copy.

An unqualified second launch leaves the foreground application alone. An explicit command is forwarded to the existing owner. Another `--screenshot` during capture returns busy. A physical shortcut can still stop a recording. For a forwarded command, exit code 0 means accepted, 1 means no owner for a status query, 2 means no confirmation, and 3 means the owner declined. Check status before repeating an unconfirmed action. Acceptance describes dispatch only.

| Variable | Effect |
| --- | --- |
| `CLIPBOARDPAL_DATA_DIR` | Where history, settings and images live — a USB stick, a test profile, a second instance |

---

## Your data

History and OCR run locally. Updates contact GitHub. Optional link previews request copied URLs. Network transfer of a selected text requires a separate action. The local diagnostic report contains the last 24 operation types, outcomes and timings without their content.

```
%LocalAppData%/ClipboardPal/     (Windows)
~/Library/Application Support/ClipboardPal/   (macOS)
~/.local/share/ClipboardPal/     (Linux)
  history.json      clips, in a documented, forward-compatible format
  templates.json    locally saved template names and bodies
  saved-searches.json  names and criteria of smart collections
  settings.json     everything the settings window edits
  images/           captured pictures
  backups/          copies made before a risky rewrite
```

If history cannot be read, saving pauses. When available, you can review a last good copy and
confirm recovery in History & privacy. A damaged original is archived separately in `backups/`.
Clearing history removes the managed recovery copy and retains damaged-file archives.

Use **History & privacy → Excluded apps** to leave copies from selected applications out of history.
On macOS, ClipboardPal checks the source declared on the pasteboard and watches application switches.
With exclusions enabled it skips ambiguous copies at a switch. Background writers that omit a source
can still look like the active application.

On Linux, filtering external copies requires a local X11 session with XFixes and XRes 1.2. With exclusions enabled, ClipboardPal skips copies when their source cannot be verified, including on Wayland.

On Linux, automatic paste requires a verified X11 window. On Wayland or when the destination is unknown, paste manually into the intended window. The item stays in the queue.

---

### Transfer one clip

Select a text card or an image with recognized text and press **Ctrl/Cmd+K → Share selected text…**. Check the preview and choose a method. On the other device choose **Receive text…**, enter the message password and review the result. Only **Add to history** imports the text. Closing the preview discards it.

| Method | How to use it |
| --- | --- |
| Encrypted file | Create a new `.clipshare` file and move it to the other device. Existing files are preserved. |
| Nearby device | Select the private IPv4 address on the sending computer. Enter the two-minute code on the receiving device and confirm the peer address on the sender. Keep the two devices on a trusted local network. |
| My server | Use an existing HTTPS WebDAV folder with GET and create-only PUT. Provide separate server credentials when required. Share the folder address and file code. Remove the encrypted object from your server when finished. |

Send the password separately. A transfer carries up to 64 KiB of UTF-8 text with no source app, picture, queue or clipboard history. The recipient rejects messages after seven days. Expiration does not delete exported files. Identical text in history or Trash is skipped. A full history is left intact. No automatic paste, retry or background sync occurs. [Protocol and limits](./docs/EXTENSIONS.md#manual-exchange).

### Back up or restore history

Open **Settings → History** to measure file sizes and check how many image references were unavailable on load. The local diagnostic report separates a failed save from pending cleanup.

Before clearing history, [check the counts](./docs/screenshots/history-clear.ru.png) for active cards, trash, and entries hidden because a PNG was unavailable. Pinned cards and the main queue are included in the total. If the list changes while you decide, open the preview again. Clearing removes the managed recovery copy. The system clipboard, exported files and damaged-history archives stay in place.

Choose **Back up with password…** to encrypt a new `.clipboardpal` file outside the active profile. Keep the password separately. It cannot be recovered. **Back up without encryption…** creates a readable archive. Both options include saved history, the main queue and named queues in order, manual collections, trash, OCR and referenced PNGs. Keep it private. Templates, saved searches, settings and old recovery archives are excluded. Export stops on unavailable pictures or an inconsistent snapshot.

**Restore to new profile** creates a separate directory. Select the final location before extraction, as image paths in the restored profile are absolute. Launch with `CLIPBOARDPAL_DATA_DIR` set to the created directory. Monitoring starts off. Restored trash gets a 30-day review period from the first successful load. The existing profile is left in place. See [the data format and limits](./docs/ARCHITECTURE.md#portable-history) and [the acceptance plan](./docs/WORKFLOWS.md).

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
git clone https://github.com/RASLK/ClipboardPal.git
cd ClipboardPal
dotnet run --project src/ClipboardPal.App -c Release
```

Publishing for a runtime identifier produces a self-contained executable. The native PP-OCRv5
runtime is available on the platforms listed in the OCR table.

```bash
dotnet publish src/ClipboardPal.App -c Release -r win-x64   -o publish/win-x64
dotnet publish src/ClipboardPal.App -c Release -r osx-arm64 -o publish/osx-arm64
dotnet publish src/ClipboardPal.App -c Release -r linux-x64 -o publish/linux-x64
```

With an existing checkout, run `dotnet test ClipboardPal.sln -c Release` from the root. Start the app from `src/ClipboardPal.App` with `dotnet run`. It starts in the background. Use `dotnet run -- --show-panel` for an immediately visible panel. Only one instance can own a given profile.

| Workflow | Assets |
| --- | --- |
| `windows-pack.yml` | `.msi`, `.zip`, `.sha256sum` |
| `macos-pack.yml` | `.dmg`, `.sha256sum` |
| `linux-pack.yml` | `.AppImage`, `.zip`, `.sha256sum` |
| `ci.yml` | Debug and Release on three operating systems for PRs and main. PR builds are downloadable for seven days |
| `release-branch.yml` | checks the main branch ancestry and the current tag before choosing the greater of the project version and the next patch |
| `release.yml` | rehearses on manual dispatch. A stable version tag runs CI and publishes the verified packages |
| `release-publish.yml` | verifies the eight packages, eight SHA-256 files and the tag’s commit before and after publishing |

---

[Release checklist and recovery](./docs/RELEASE.md) · [Automated acceptance](./docs/WORKFLOWS.md)

## Architecture

[Dependency map and capture pipeline](./docs/ARCHITECTURE.md) · [Contributor and agent guide](./AGENTS.md) · [Verification notes in Russian](./docs/QUALITY.ru.md)

```
src/
  ClipboardPal.Core/    models, view models, storage, platform contracts
  ClipboardPal.App/     Avalonia UI and the platform implementations
```

`ClipboardPal.Core` knows nothing about Avalonia; everything platform-specific sits behind a
contract (`IClipboardWatcher`, `IGlobalHotkeyService`, `IPasteService`, `IOcrService`,
`IFeedbackOverlay`, …) and is implemented under `App/Platform/`.

| Layer | Choice |
| --- | --- |
| UI | Avalonia 11 with FluentTheme, compiled bindings |
| Runtime | .NET 10 |
| MVVM | CommunityToolkit.Mvvm source generators, partial properties |
| Hotkeys and pointer | SharpHook (libuiohook) |
| OCR | Apple Vision / Windows.Media.Ocr / PP-OCRv5 on ONNX Runtime |
| Serialization | System.Text.Json source generation |

---

## License

See the repository license file if present; otherwise all rights reserved by the author.
