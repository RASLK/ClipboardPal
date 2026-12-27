# ClipboardPal acceptance plan

The starting point is the local working tree over `8f0125c`, including its untracked sources. The baseline is not reproducible from that commit alone. This file records **requirements and verification gates**. A row is not a claim that the feature has shipped. See [the dependency map](ARCHITECTURE.md) for runtime ownership and [the verification record](QUALITY.ru.md) for measured results.

## Architecture and invariants

1. The desktop lifetime owns native windows, hooks, and command delivery. A second process can request a specific action from the owner of the same profile. A background launch must leave the foreground app alone. A stale request must never be replayed after a timeout.
2. The panel coordinates keyboard focus and presents the current selection. The history model owns filters, queue order and publication of search results. The same guarded clipboard path serves all paste commands. Check the target window, input generation and clipboard receipt at the point of delivery.
3. Content analysis and transformations belong in Core. A draft can be discarded. Only explicit confirmation may replace clipboard data, launch an external action or save an export. Never run copied commands or fetch copied text for analysis.
4. The capture editor owns one selection and cancellation scope. Distinguish display coordinates, source pixels and exported pixels. Stored geometry never implies permission to capture a screen. Start a burst only after selection and an explicit request. Do not retain pixels between sessions.
5. Storage owns recovery, retention and image references. Measure before replacing JSON. A migration must preserve older profiles, unrecognized fields, pinned and queued items, OCR, image links, search semantics and recovery guarantees. Keep the original until the replacement passes a read-back.
6. Platform adapters own native handles and codecs. Common logic has no Avalonia dependency. One owner stops each worker, timer and in-flight request. Status and reports contain bounded counts and predefined states. Exclude clipboard contents, images, recognized text, window titles, user paths and raw exceptions.

## Delivery order

| Area | Work to verify | Acceptance evidence |
| --- | --- | --- |
| Launch and focus | Silent background startup, explicit panel, settings and capture commands, status, repeat launches and update restart | One owner per profile. No popup on a normal launch. Duplicate commands do not toggle off a panel or stop a recording. Test timeouts, teardown, app switching, multiple Spaces and the bottom edge after hiding. |
| Keyboard and search | Edit the query, keep separate filters by space, show active conditions, add typed queries, match highlighting, typo and layout support, command palette, preview, pin, queue, copy, plain text, OCR and undo | Edit in the middle of a query, switch spaces and return to it. Never paste from superseded results, a focused menu or the wrong app. Verify keyboard-only and pointer paths. |
| Panel and organization | Cards, compact rows and split preview, source details, separate activity times, collections and smart rules, named queues, reorder, combine, undo and explicit next-field traversal | Retain the selected clip across updates and restored order after restart. Never reorder under an active selection or advance after a change of destination. |
| Local content tools | Context commands for JSON, SQL, links, identifiers, times, colors, lines, Base64, paths and QR. Text, structured and image comparison, templates, date and input fields, app-aware suggestions | Malformed input preserves the draft. Large comparisons have limits and cancellation. User sees the final value before insertion. No external traffic or implicit execution. |
| Screenshots | Repeat a region, refine edges, magnifier, size and ratio, window, element, delayed, scrolling and multi-area capture | Check native scale, display changes, unavailable capture capabilities, accurate edges and exclusion of controls. Discard invalid geometry. |
| Editing and OCR | Editable labels and objects, alignment, redaction, blur, drawing, styling, crop, framing presets. Optional OCR review and modes for code, tables, numbers and multiple regions | Inspect rendered exports including Unicode, undo and opaque redaction. Cancel review without changing the clipboard or history. Keep direct recognition fast. |
| Motion and video | Burst strip, deduplication, multi-frame selection and export, pre-roll countdown, GIF and WebP, MP4, pause, stop, trim, optional cursor, clicks, audio and input indicators | Measure actual cadence and duration per platform. No preselection sampling. Test cancellation, partial failure, disk limits, private input exclusion and decoder interoperability. |
| Privacy and portability | Disk usage, missing images, cleanup preview, forget a clip, temporary privacy, optional lock, portable backup, restore validation | Confirm destructive choices. Test an isolated profile after restart, a missing image, a corrupt archive and a changed root. Report retained archives separately. |
| Reliability | Operation timings, diagnostic causes, resource lifetime, memory and large-history benchmarks, SQLite and transient OCR worker experiments | Match inputs and recovery semantics. Record UI, memory and worker peaks and return to idle. Compare sustained and cold usage. Do not generalize a synthetic measurement to the desktop. |
| Appearance | Theme-specific artwork, Graphite, Nordic, Aurora, Forest, Paper, Midnight, Autumn, New Year refinements, density, scale and motion controls | All six languages and four docks. Check legibility, focus, reduced motion and stable click targets before and during each transition. |

## Implementation checkpoint, 26 December 2026

The local changes below have consumer tests. See [the dated results and limitations](QUALITY.ru.md) for what actually ran. The next column identifies remaining work that cannot be inferred from a green test run.

| Area | In the current tree | Next acceptance case |
| --- | --- | --- |
| Launch and input | Explicit per-profile commands, deadlines, status and a background launch without opening the panel. Unreadable settings stop startup before history and hooks. Invalid bindings cannot take over typing. Linux sessions without a verified X11 destination keep the queued item for manual paste. | In a dedicated desktop session, verify tray, terminal, login and update launch. Switch applications while the panel and a modal are open, then click through the entire hidden edge. Check automatic X11 dispatch and manual Wayland fallback. |
| Panel | Cards, rows, preview, command palette, keyboard commands, separate search per space, combined qualifiers, optional highlighting and spelling suggestions on empty results, saved rules, manual collections, main and named queues with independent order, advancement and explicit field-by-field paste. | Check native paste and exit with an editor open. Investigate outliers after clearing and retyping. Exercise multi-field input on native backends with two windows of one application. |
| Content | Twenty-five transformations including Base64 and local path tools, drafts, text and structured JSON comparison, template fields, contextual suggestions and comparison of saved PNG images. | Add QR workflows with strict bounds. Check app-specific suggestions against source exclusions. Exercise native window placement and zoom across displays. |
| Capture | Reopen a confirmed selection, refine coordinates, fix dimensions, fit five aspect ratios, inspect frozen pixels, choose a still or trim a burst, record after a countdown and review a crop or up to eight regions with bounded clipboard confirmation. GIF, WebP and optional silent MP4 are available. | Verify native pixels, monitor changes, window capture, scrolling, ratios and native OCR across multi-region reviews. Extend the editor with editable labels, alignment and framing. Explore pause, trimming of live recordings and opt-in input or audio tracks. |
| Privacy | Temporary pause, storage usage, image availability, full-clear preview in Settings, immutable history snapshots, validated v1, v2 and password-protected v3 archives, portable list references and restoration into a new profile. | Extend previews to selective retention, define permanent erasure across active data, recovery copies and independent backups, test an optional lock across sleep and resume. |
| Presentation and cost | Twelve appearance choices including system mode, theme art and reduced motion. Matched experiments for SQLite and OCR workers, synthetic panel cycles and paired search measurements. | Verify density, text scale, real frame time and resource stability on all native backends. Resolve long-tail delays with controlled comparison before choosing a storage or OCR change. |

## Panel regression paths

See the [ten panel and capture goals](PANEL-GOALS.ru.md) and [measured limits](QUALITY.ru.md). These are checks on the current working tree. A packaged macOS application has a separate startup path. Do not launch an app bundle, even with a temporary profile, during another person's desktop session. A background launch can change the active application through the Dock. Use the headless test assembly for regression and media fixtures.

- Run `PanelActionBar`, `PanelCommands` and `ClipContent`. Hold Space, tab to a new button and release with and without a pointer press. Try a repeated Enter, a modified Enter and queue followed by arrows. Only the intended clip and action may be published.
- Run `ThemeGallery`, `ThemeArtwork`, `PanelMotion` and `SettingsInteraction`. Check the narrowest settings window in all six languages. Verify the System split tile, static thumbnails, selected indicator, reduced motion and timer shutdown.
- Run `CaptureClarity`, `OcrRegionEditing`, `CaptureWorkflow`, `RecordingPreparation` and `BurstMp4Integration`. Cover an incomplete drag, a held copy shortcut, a text input and the inactive macOS host. Confirm reordering and cancellation leave the clipboard untouched.
- Run `HistorySafety`, `Thumbnail` and `WarmSearchAndClearMeasurement`. Cover invalid bytes, old encodings, cancellation while waiting for the decoder, extreme aspect ratios and page updates re-entered by notification handlers.

Use one separate empty directory per enabled output. Set `CLIPBOARDPAL_THEME_SHEET_DIR` for `RenderPanelThemeArtDocumentation` to compare all twelve gallery tiles with the matching panel artwork. The panel fixture writes the GIF directly. For the capture GIF use the four `EditorGoalsRenderTheSameSyntheticFrame` PNGs in Screenshot, Markup, Text and Recording order with a two-second delay per frame. The fixtures use generated data only.

Run [PanelMotion](../tests/ClipboardPal.Tests/PanelMotionRenderTests.cs) and [SettingsInteractionTests](../tests/ClipboardPal.Tests/SettingsInteractionTests.cs) for the selection, queue, preview and settings transitions. The tests sample rendered pixels during the transition and check input targets, scroll boundaries and reduced motion. For a clean XAML check, run `dotnet build src/ClipboardPal.App -t:Rebuild -warnaserror:AVLN3001`.

To reproduce the guide, set `CLIPBOARDPAL_PANEL_EFFECTS_DIR` to an empty directory for `PanelEffectsDocumentationFrames`. Set `CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR` to a separate empty directory for `RenderAppearanceCollectionDocumentation`. The first fixture steps the panel interaction clock. The second records the settings window with its own timers and saves the measured intervals between frames. Both use synthetic profiles. For the still panel views and the Russian queue and selection examples, point `CLIPBOARDPAL_PANEL_CAPTURE_DIR` at another empty directory and run `CapturePanelDocumentation`. Check the selected header dot, the entire card outline during navigation and the plus-to-check transition after queueing.

| Scenario | Automated evidence | Remaining check |
| --- | --- | --- |
| One clip belongs to the main queue and two named queues. Switch queues during a search or a pending paste. Only a posted event may advance the original list when enabled. | [Panel commands and conflicts](../tests/ClipboardPal.Tests/NamedQueuePanelTests.cs), [pending dispatch](../tests/ClipboardPal.Tests/NamedQueueHandoffTests.cs), [scope changes](../tests/ClipboardPal.Tests/NamedQueueScopeTests.cs) | Repeat with an isolated native destination. Check focus changes between the last platform check and dispatch. |
| Start from a filtered page. Change fields, reactivate while saving, switch windows or clear history during publication. | [Queue snapshot and persistence](../tests/ClipboardPal.Tests/FieldPasteSequenceTests.cs), [panel input](../tests/ClipboardPal.Tests/FieldPastePanelTests.cs), [layout and languages](../tests/ClipboardPal.Tests/FieldPasteViewTests.cs), [clipboard ownership](../tests/ClipboardPal.Tests/FieldClipboardReceiptTests.cs) | Check destination acceptance in an isolated desktop session, including controls sharing one native handle. |
| Move visible items through a filter, preserve hidden slots and archive independent orders. Quit with a confirmed change in progress. | [Projection](../tests/ClipboardPal.Tests/NamedQueueOrderTests.cs), [archive restore](../tests/ClipboardPal.Tests/HistoryArchiveListsTests.cs), [shutdown](../tests/ClipboardPal.Tests/LibraryShutdownTests.cs) | Quit through the actual tray during a slow write and reopen the same synthetic profile. Ensure no hidden window receives clicks. |
| Change the query while the same clip stays selected. Respect source fields, keyboard layout, script direction, zero-width patterns, newlines and truncation. | [Source ranges](../tests/ClipboardPal.Tests/SearchHighlightTests.cs), [rendered pixels](../tests/ClipboardPal.Tests/PanelHighlightTests.cs), [settings](../tests/ClipboardPal.Tests/SettingsInteractionTests.cs) | Inspect fallback fonts, mixed display scales and contrast on native backends. |
| Alternate highlighting on and off on 10,000 clips. Compare IDs and order for one hit and a full page, then clear the field. | [Paired frames and input stages](../tests/ClipboardPal.Tests/PanelEnduranceTests.cs), [timing and limitations](QUALITY.ru.md) | Investigate long-tail input and layout pauses. Keep the first-frame target for clearing as well as typing. |
| Switch layouts, restore a page after filtering and reuse a card after a pointer press, an image or an edit. | [Card lifetime](../tests/ClipboardPal.Tests/PanelRecyclingTests.cs), [selection and scrolling](../tests/ClipboardPal.Tests/PanelModeTests.cs), [localized small windows](../tests/ClipboardPal.Tests/NamedQueuePanelTests.cs) | Repeat with native text composition and monitor changes. Track retained trees, decoded images and memory through the long soak. |

### Removing and undoing cards

1. At the default 296-pixel panel height, open the [options menu](screenshots/panel-menu.ru.png) and click the last action without scrolling. Reach the card submenu with the keyboard and pin a card. Check the [panel confirmation](screenshots/panel-clear.ru.png) with a narrowed query. The count includes available unpinned cards outside the query. Tray clearing uses that same scope even when Trash was the last open tab.
2. Verify [cancel, stale review, inaccessible storage and shutdown](../tests/ClipboardPal.Tests/PanelClearConfirmationTests.cs). The prior files and cards survive a failed primary replacement. A successful scoped clear keeps unavailable records and writes the surviving cards to the recovery copy. Closing an already approved preview leaves the writer with the profile. A full clear from Settings must never join a partial operation and report full success.
3. Enable Trash, remove a card and [undo the move](screenshots/panel-undo.ru.png) with the button or Ctrl/Cmd+Z. Check the [six languages](../tests/ClipboardPal.Tests/PanelUndoTests.cs), the 200-pixel horizontal dock and compact rows. Search and title editors keep their undo operations. Confirm that a deleted [combination member](../tests/ClipboardPal.Tests/RetiredMarksTests.cs) cannot intercept Enter on another card.
4. Repeat with [a pending filter](../tests/ClipboardPal.Tests/FilteredUndoTests.cs), a hidden panel, a full history, newer duplicates, changed queue positions and a permanent deletion from Trash. Verify selection, order, quick slots and queue membership after reopening. [Model tests](../tests/ClipboardPal.Tests/HistoryUndoTests.cs) also check notification counts on 10,000 cards.
5. Hold [clipboard and platform responses](../tests/ClipboardPal.Tests/RetiredClipDeliveryTests.cs) separately. Stop an unposted paste after its source is retired. For a posted action, consume only its original staging slot if configured. Repeat [field delivery](../tests/ClipboardPal.Tests/FieldPasteSequenceTests.cs) in both queues before and after Undo and with a failed write. A changed series must stop. Repeat the real focus handoff only on an isolated desktop.

## Next panel scenarios

1. Compare full-page recovery with and without a rename, a stale search or an unavailable image. Examine slow frames separately from median and p95. The synthetic timing run records reusable containers, template roots and child buttons. Include native input, compositor time and memory after the panel returns to idle in a dedicated session.
2. Verify [opt-in corrections](../tests/ClipboardPal.Tests/PanelCorrectionTests.cs) on native keyboards with composition, a screen reader and long displayed words. Preserve [query scope and stale-result rejection](../tests/ClipboardPal.Tests/SearchCorrectionTests.cs). Check each locale with reduced motion and a narrow panel. Keep exact matches first and never mix suggested words into a queue.
3. Keep multi-field insertion explicit. Preview the next field, require a deliberate advance and stop on a changed target, missed clipboard receipt or manual paste. Test repeated Enter, cancellation, focus loss and retry without duplicating text or modifying another queue.

### Field-by-field paste

Start with at least two saved text cards on one visible queue page. Confirm the preview of the first value. The user moves to the next field, opens the panel and explicitly confirms the next value. Sending Tab or a second paste automatically would risk filling the wrong control. Never infer that a destination accepted text from a successful native post.

| Transition | Required evidence | Failure behavior |
| --- | --- | --- |
| Start to preview | A snapshot of the ordered IDs and the active queue, plus an identifiable destination window | Keep manual copy available when the platform cannot identify the destination. Do not retain native handles indefinitely. |
| Preview to dispatch | The same queue revision and selected card, fresh input sequence, target validation and clipboard receipt | Stop on a newer action, missing receipt, held modifiers or changed window. Never reuse an earlier receipt. |
| Dispatch to next preview | A posted event and, where configured, a committed queue change | Show the outcome without replaying. Manual paste, conflict and ambiguous outcomes require a deliberate decision. |
| Next preview to dispatch | A new user action in the same window and a freshly captured field | Reject a new window of the same application. A different field in the original window is intentional. Repeated key-down cannot count as confirmation. |
| End or abandon | Explicit cancel, profile shutdown or a change of destination | Release the session and any native references. Do not persist the preview, target or entered values. |

Use the existing [paste coordinator](../src/ClipboardPal.App/MainWindow.axaml.cs) and [platform adapter](../src/ClipboardPal.App/Platform/PlatformPasteService.cs). The current [target interface](../src/ClipboardPal.Core/Abstractions/PlatformServices.cs) exposes disposal only. Comparing two interface references or process IDs cannot prove window identity. Check the original window separately from the fresh control using [macOS accessibility](../src/ClipboardPal.App/Platform/MacPasteTarget.cs), the Windows window and process pair or the [X11 destination](../src/ClipboardPal.App/Platform/X11Paste.cs). Test fake destinations first, then two synthetic windows of one process on each supported OS. The [session owner](../src/ClipboardPal.App/MainWindow.FieldPaste.cs) releases the window identity on cancellation or after two minutes of inactivity per step. The [Win32 focus checks](../tests/ClipboardPal.Tests/WindowsPasteFocusTests.cs), [X11 ancestry checks](../tests/ClipboardPal.Tests/X11FieldFocusTests.cs) and [identity tests](../tests/ClipboardPal.Tests/PasteWindowIdentityTests.cs) run with synthetic handles. A headless overlay and a simulated menu-only key route cannot establish the platform popup event order.

## Comparing two saved images

1. [Mark](../src/ClipboardPal.App/MainWindow.Tools.cs) two image cards in either order. The header, Enter, options menu and command palette now offer **Compare images**. No OCR is required. With two recognized texts, Ctrl/Cmd+D compares the text or JSON and Ctrl/Cmd+E opens the draft. A mixed selection with missing text stays intact and explains what to unmark.
2. [Open the pair](../src/ClipboardPal.App/MainWindow.ImageComparison.cs) in mark order. Hiding the panel drops its paste target. Reopening while the comparison is visible activates the same window. Removing or excluding either clip clears the pair. Closing cancels the request. Shutdown joins a late decoder.
3. [Inspect both sides](../src/ClipboardPal.App/ImageComparisonWindow.axaml.cs) using linked zoom and pan. Equal dimensions allow an original-resolution pixel count. For different sizes show the two dimensions. A reduced map highlights the first difference with a ring. The workflow never copies, writes a file or starts OCR.
4. [Panel tests](../tests/ClipboardPal.Tests/ImageComparisonPanelTests.cs) cover the input routes and closure. [Window tests](../tests/ClipboardPal.Tests/ImageComparisonWindowTests.cs) check the rendered marker, layout in six languages, errors and cancellation. [Loader tests](../tests/ClipboardPal.Tests/ImageComparisonLoaderTests.cs) exercise local paths, transparent and low-alpha channels, malformed input, unsupported formats, oversized images, and retry. [Core tests](../tests/ClipboardPal.Tests/ImageComparisonTests.cs) verify that scaling does not change pixel counts.

For an isolated measurement, set `CLIPBOARDPAL_COMPARE_SAMPLE_DIR` to a new empty directory and run `OptionalRetinaPairMetrics` in Release. The fixture writes `image-comparison.csv` with timing and sampled process memory for two synthetic 3456 × 2234 images. Use `CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR` with `RenderImageComparisonDocumentation` to reproduce the [pair](screenshots/image-comparison.ru.png) and the [difference map](screenshots/image-comparison-difference.ru.png).

## Reviewing and exporting a burst

1. Select a region and explicitly start a burst. Stop early or let it finish. Repeated images retain distinct timestamps. A partial failure identifies the interruption and preserves completed frames.
2. Open **Filmstrip**. Check the first and last frame, keyboard focus, rapid navigation, single-frame use after switching to live mode, and Back without changing the source. Holding Escape must not copy a still after dismissing the strip.
3. Cover a recognizable area, select two or more frames and export. Decode the file and verify order, colors, coverage including the last row and column, duration, and unchanged clipboard. Test an unavailable folder, cancellation and another attempt. Confirm that no new desktop read took place. An incomplete layout or a clipped annotation canvas must never expose unmarked pixels.
4. Check the memory limits. Above 16,777,216 pixels, use a single frame. MP4 also counts padding to even dimensions. Above 25,165,824 pixels or 8192 on either side the editor slider remains available when the filmstrip cannot open the preview.
5. In a separate desktop session, verify keyboard delivery on the nonactivating macOS panel, tray stop and discard, first-folder selection, picker dismissal, display changes and shutdown on each backend. Physical input, a native picker and a real compositor require dedicated runs.

Run `Burst` and `CaptureWorkflow` tests plus live recording regressions. Use trusted local FFmpeg and ffprobe binaries with the existing opt-in variables. For generated documentation, point `CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR` at a fresh empty directory and run `RenderBurstStripDocumentation`. For isolated Release timing, give `OptionalRetinaBurstSampleMetrics` a new `CLIPBOARDPAL_BURST_SAMPLE_DIR`. The output `frame-burst.csv` measures stop through availability of compressed frames in memory, before the editor paints.

## Recovering an interrupted operation

- Change the synthetic live display between attempts. Fail a write, cancel a picker and let OCR return no text. Retry before touching the source selector. Compare pixels, masks, display read counts and clipboard revisions. Select **At confirmation** to request a fresh read. Check that reviewing a draft, cancelling the session and dismissing a picker have distinct outcomes.
- Complete a recording, fail a write after consuming a prefix, cancel the next picker, then choose a local destination. Verify the entire file, exactly one encoder run, one success signal and no remaining temporary file. Test window close, explicit discard and app shutdown separately. Change displays during a read and again after the last accepted sample. Only the former invalidates that sample.
- Press on a card body and release on a nested action. Immediately click the original point. Expect one paste. Change the search, target, queue and clipboard revision during separate gestures. Verify that a stale gesture never dispatches, dequeues or recommends pasting an unrelated clipboard value.
- Pause and resume while the panel is hidden. Verify the exported tray item after expiration and after disabling clipboard access, including on platforms without menu-open notifications. Preview a shorter retention period, pin an affected card, then apply. A stale selection needs another review. Repeat with an unavailable writer and after relaunch.
- Run the corresponding tests with the filter below. Use a separate idle desktop to exercise the actual system picker, focus, global shortcuts, display changes and permission prompts.

```sh
dotnet test ClipboardPal.sln -c Release -m:1 --filter 'FullyQualifiedName~CaptureWorkflowTests|FullyQualifiedName~RecordingRecovery|FullyQualifiedName~Mp4CaptureUiTests|FullyQualifiedName~PanelIntent|FullyQualifiedName~ManualPaste|FullyQualifiedName~RetentionPreview|FullyQualifiedName~ClipboardPrivacy|FullyQualifiedName~ThumbnailPressure'
```

## Recording a live selection

1. Select **Record** and check the format, frame rate, duration and destination. The source remains the live selection with its marks, including when a frozen still is displayed. The rate and format persist. The usual folder remains available after using the one-off destination picker.
2. Start immediately or after the countdown. Pause while a frame is pending, resume, then stop or discard. Verify that the clock and decoded playback exclude the pause and that the countdown and controls stay outside the recorded pixels. When the selection leaves no room for an indicator, the editor shows the recording shortcuts supplied by the existing keyboard listener. Try the displayed shortcuts without a tray. The default pause and discard chords are Ctrl+Shift+F8 and Ctrl+Shift+F9. On macOS, hold Fn if the top row normally controls media. During preparation, Esc still cancels the countdown.
3. Use synthetic frames to verify order, padding for odd MP4 sizes, playback duration, source loss, cancellation and another recording after FFmpeg exits. Run `ManagedRecordingTests`, `RecordingIndicatorTests`, `RecordingPreparationTests`, `CaptureWorkflowTests` and `Mp4CodecIntegrationTests` with the trusted tool paths described in [AGENTS.md](../AGENTS.md).
4. Measure live FPS per desktop backend. On macOS, Screen Recording permission and per-frame `screencapture` startup affect cadence, especially at Retina sizes. On Windows, each GDI virtual-desktop read and crop takes time that depends on total desktop size. On Linux, X11 prefers a proven root origin, and Wayland coverage depends on the compositor and installed helper. Multi-display desktop captures require a known origin. Across all three, slower reads reduce the rate of new pictures while preserving active playback time. Verify native stop, discard, pause and tray availability separately.

A local export is committed after the complete file has been written to a staging path. A storage provider that only supplies a stream accepts a completed recording through a new empty document. Cancelling during that copy can leave bytes in the document because the provider offers no atomic replacement. ClipboardPal suppresses the success notification when cancellation is requested.

## Combining regions of a screenshot

1. Open **Text from regions** on an annotated screenshot in both Live and Frozen mode. Check [the capture path](../tests/ClipboardPal.Tests/OcrRegionsWorkflowTests.cs) for unchanged capture count, exact source pixels on each side of the mask, sequential OCR and zero writes before **Copy**.
2. Draw and resize boxes, zoom, pan, add a frame with Space, adjust it with the keyboard and reorder rows. [Canvas tests](../tests/ClipboardPal.Tests/OcrRegionCanvasTests.cs) verify original pixel coordinates. [Plan tests](../tests/ClipboardPal.Tests/OcrRegionPlanTests.cs) cover duplicates, ordering, limits and recovery after freeing space.
3. Interrupt the second recognition by Stop, the shared deadline or closing the window. Preserve the completed result on retry and reject late output. [Review tests](../tests/ClipboardPal.Tests/OcrRegionsViewTests.cs) exercise a synthetic backend, manual edits, replacement, append and hit targets in every language. [Core tests](../tests/ClipboardPal.Tests/OcrRegionReviewCoreTests.cs) cover exclusivity, temporary files, cancellation and clipboard receipts.
4. Inspect the [regular](screenshots/ocr-regions.ru.png) and [compact](screenshots/ocr-regions-compact.ru.png) synthetic examples. Repeat on native displays with platform scaling, keyboard focus changes, large captures and each applicable OCR engine. A headless window cannot verify system permissions, physical input or engine recognition quality.

## Clearing history from Settings

1. Inspect [the confirmation](screenshots/history-clear.ru.png) in each language. Open it from History with a filter or a named queue active. Check live, trash and unavailable counts. Pinned and main-queue counts overlap those groups. Escape, default Enter on Cancel and closing the owner must leave storage alone.
2. Keep the dialog open while the watcher accepts a new clip or refreshes a duplicate. Also try a pin, queue change or replacement with the same count. Reject a stale confirmation and require a new review. An unreadable profile cannot be cleared.
3. After confirmation pause the writer and capture a duplicate followed by a different card. Exercise both display orders and one remaining slot, cancel and retry, then reopen. Check [card identity and quick slots](../tests/ClipboardPal.Tests/HistoryClearSelectionTests.cs). Later copies follow the configured history limit once the storage decision is known.
4. Force a [filesystem refusal](../tests/ClipboardPal.Tests/HistoryClearRecoveryTests.cs) and compare the prior copy byte for byte. Block PNG deletion and distinguish a committed clear with outstanding cleanup from a rejected write. Confirm a subsequent successful write removes the retired file. Reopen [Settings during a write](../tests/ClipboardPal.Tests/SettingsHistoryClearTests.cs) and ensure the old size calculation cannot reappear.
5. Native acceptance still needs an isolated profile, actual window focus and a live watcher. Test long writes and OS-specific file access failures. Keep exported archives, the system clipboard and damaged-history archives out of the clear.

## Verification gates

- For each slice run focused regression tests including negative paths, then Debug and Release for shared changes. Check tracked and new files, localization, accessibility, disposal and an independent review of risky changes. Keep actual results and platform gaps distinct.
- Measure p95 from the initiating event through the first visible frame. Targets are 50 ms for a warm panel and 100 ms for search, clear and re-entry over 10,000 clips. Capture feedback has a 100 ms target. Check adjacent visible selection within a display frame. Record hardware, sample size, cold start and missed frames.
- Run 10,000 panel cycles with synthetic data. Track process and child memory, decoded surfaces, open windows, file handles and idle CPU where available. Require no intercepted hidden clicks, wrong-window pastes, lost acknowledged saves or orphaned workers. Multi-day observation is outside this acceptance run.
- Use synthetic fixtures only. Native keyboard, clipboard, screen, microphone, system authentication and installer tests need an isolated machine or a coordinated session. Test app launch and terminal launch separately. Keep release workflows unchanged.

### Repeating the panel measurements

Run the Release suite first to compile the current sources. From the repository root, run these separately on a quiet machine with the dependencies already restored. Each invocation writes aggregate timings to its own fresh temporary directory. Capture paths and test inputs are synthetic. The commands do not start a desktop instance.

```sh
motion="$(mktemp -d)"
efficiency="$(mktemp -d)"
CLIPBOARDPAL_MOTION_SAMPLE_DIR="$motion" DOTNET_PROCESSOR_COUNT=2 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~PanelMotionDrawingAllocationSample'
CLIPBOARDPAL_SEARCH_EFFICIENCY_DIR="$efficiency" DOTNET_PROCESSOR_COUNT=2 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~WarmSearchAndClearMeasurement'
samples="$(mktemp -d)"
history="$(mktemp -d)"
CLIPBOARDPAL_HISTORY_SAMPLE_DIR="$history" DOTNET_PROCESSOR_COUNT=2 nice -n 10 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~HistoryUndoBulkMeasurement'
CLIPBOARDPAL_SEARCH_SAMPLE_DIR="$samples" DOTNET_PROCESSOR_COUNT=2 nice -n 10 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~PanelSearchTimingSeparatesInputAndRendering|FullyQualifiedName~HighlightedSearchPairsKeepTheSameVisibleResults'
cycles="$(mktemp -d)"
CLIPBOARDPAL_ENDURANCE_DIR="$cycles" DOTNET_PROCESSOR_COUNT=2 nice -n 10 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~PanelEnduranceMeasuredWithSyntheticClips'
corrections="$(mktemp -d)"
CLIPBOARDPAL_CORRECTION_SAMPLE_DIR="$corrections" DOTNET_PROCESSOR_COUNT=2 nice -n 10 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~CorrectionSearchTimingOnSyntheticHistory'
overscan="$(mktemp -d)"
CLIPBOARDPAL_OVERSCAN_DIR="$overscan" DOTNET_PROCESSOR_COUNT=2 nice -n 10 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~PanelOverscanKeepsResultsAndScrollTargetsStable'
```

The overscan run writes 100 alternating pairs to `overscan.csv`. Compare the previous cache length of 0.10 with the configured 0.03 in both orders. Confirm that the realized container counts differ after warming the viewport. Compare median and p95 for clearing search and reaching the last card. The test checks the result order, both scroll targets and focus after each change.

Check the test totals and the CSV sample counts. The search run should contain 400 highlight rows, 400 recovery rows, 1,200 stage rows and 200 clear samples per adapter. The frame measurement ends when the forced headless capture returns. The recovery file distinguishes template reuse with the same clip from rebinding to a different clip. Timing observers record aggregate thread pool and GC counters only when enabled by the fixture. The second should report 10,000 openings and 100 searches. The third should list 100 observations per scenario and preference. A regular unit run uses smaller fixtures. Compare the same hardware, input method and history shape. Record both p95 and the worst observed frame.

To isolate the worker queue, run only `PanelSearchTimingSeparatesInputAndRendering` in a fresh directory with `DOTNET_PROCESSOR_COUNT=2`. Repeat with the same processor count and `-p:ThreadPoolMinThreads=8`, allowing the Release build to regenerate its runtime configuration. Rebuild once more without the property and repeat the original condition. Keep all processor and worker overrides confined to the experiment. Inspect the generated runtime settings and verify the final run uses the defaults.

### Measuring the first capture frame

```sh
capture="$(mktemp -d)"
CLIPBOARDPAL_CAPTURE_SAMPLE_DIR="$capture" DOTNET_PROCESSOR_COUNT=2 dotnet test ClipboardPal.sln -m:1 --no-build -c Release --filter 'FullyQualifiedName~CaptureShowsOneHostAndRenders'
```

Check 100 alternating Live/Frozen pairs in each of `capture.csv` and `capture-worker.csv`. The first series retains the original synchronous synthetic PNG encoder. The second runs that same encoder on the bounded desktop worker. Each opening encodes a new full-size image. Neither series reads the real screen. The test checks a center pixel of the initial Skia frame, selects the full display, verifies Copy is available and checks that the provider was called once.

`frame_ms` runs from editor construction through the first rendered frame. `source_ms` measures acquisition up to the provider result, including any desktop crop. `host_ms` ends at the show request. The hidden host can be prepared during acquisition, so these durations overlap. `selection_ms` is an independent observation from the full-screen click to the next rendered frame. Native shortcut delivery, AppKit, the display provider and compositor require a dedicated desktop check. The local diagnostic stages `CaptureInitialRead` and `CaptureHostShown` distinguish acquisition and presentation requests.

### Checking interaction budgets

Use the directories generated above for a single build. The [budget check](../benchmarks/interaction.py) validates 11 memory checkpoints, the 10,000-opening summary, the 100-search summary, 1,200 routed and keyboard events and 400 editor openings on the same display size. It uses nearest-rank p95 for the raw frame samples. The 14 targets include the original 12 and two worker captures. A historical report without the selection column can still be checked against its 12 targets. The command returns 0 if all headless targets pass, 1 if any target is missed and 2 for missing or invalid data. Run it on an idle machine before comparing branches.

```sh
python3 -B benchmarks/test_interaction.py
python3 -B benchmarks/interaction.py "$cycles" "$samples" "$capture"
```

### First frame of the macOS selection panel

Run `dotnet run --file tests/macos/OverlayFirstFrame.cs -c Release` on macOS. This [standalone regression](../tests/macos/OverlayFirstFrame.cs) uses AppKit on the main thread and software rendering. It lets the native event loop run while the overlay is hidden, as it would during a slow initial capture. The test reads the alpha of a corner pixel from its own layer before and after setting a crop. Both shades must appear without ordering the panel or making it key. The test uses no screen pixels, clipboard, hotkeys or desktop lifetime. It runs separately from the headless suite in CI. Visible presentation, real pointer delivery and focus across apps still require an isolated desktop.

### Unattended macOS focus test

The CI check below builds a separate program without AppKit. It exercises the observation loop against a virtual clock and synthetic window checks. A successful simulation verifies the schedule and failure handling only. It never opens a window, runs ClipboardPal or performs the 72-hour observation.

```sh
checks="$(mktemp -d)"
swiftc -warnings-as-errors -D SOAK_MONITOR_TESTS tests/macos/HiddenPanel.swift -o "$checks/soak-monitor-tests"
"$checks/soak-monitor-tests"
```

The short native test below needs a dedicated, idle and unlocked Mac with Accessibility permission for the fixture. The command activates its own windows. Use a self-contained executable or an apphost with the runtime installed in the standard location.

```sh
fixture="$(mktemp -d)"
swiftc -warnings-as-errors "$PWD/tests/macos/HiddenPanel.swift" -o "$fixture/HiddenPanel"
"$fixture/HiddenPanel" "$PWD/src/ClipboardPal.App/bin/Release/net10.0/ClipboardPal"
```

#### Optional long observation

The long mode is disabled by default and excluded from current acceptance. It requires separate authorization and both `--soak-72h` and `--isolated-session`. Keep the [synthetic profile](../tests/macos/HiddenPanelSoak.settings.json) beside the Swift source. Compiling with the absolute path lets the runner find it from another working directory. [The profile test](../tests/ClipboardPal.Tests/HiddenPanelSoakProfileTests.cs) opens a private copy through the production loader and checks that monitoring, screen capture shortcuts and the panel shortcut are inactive. The app still starts its native input hook. The explicit isolation flag does not create an isolated desktop.

The long run opens and hides the panel every minute in a single child. It observes foreground changes from startup and checks 21 hit-test destinations in the bottom band during idle seconds, after dismissal and at the final sample. Brief nonactivating obstructions between samples can escape detection. Sleep, losing the session, a missed interval, premature exit or a foreign activation invalidates the run. Require 4,320 cycles and the full 72 hours. A quit taking five seconds or more is inconclusive because the app watchdog can return zero. The runner still allows up to 50 seconds for shutdown and fails on forced termination or unsuccessful profile cleanup.

Inspect the first, last and peak resident bytes, cumulative CPU time, window count and file descriptors. Treat unavailable samples as missing measurements. The counters cover the main child process only. Separately exercise OCR workers, decoded images, actual clipboard delivery and recording on synthetic content.

## Release acceptance for 2.1

Use the [eight goals](RELEASE-GOALS.ru.md) to review product behavior and the [release checklist](RELEASE.md) to review the exact commit. Run the synthetic tests in both configurations. Preserve the native boundaries above.

| Area | Adverse scenario and expected observation | Regression suites |
| --- | --- | --- |
| Focus | Hide while an OCR or paste request is pending. Reopen, lose focus and press a slot. The old request cannot act on either window. Recent operations stay bounded. | PanelOperations, PanelInteraction, AppDiagnostics, PasteHotkey |
| Performance | Filter 10,000 clips to a sparse collection or exclude all of them. Preserve order and avoid allocating a dense snapshot. | SearchSnapshotDensity, SearchSnapshotMeasurement, PanelEndurance |
| Editor | Change goal in each language, resize to 280 units, save during a drag and mask both fractional edges at 2× scale. Check the decoded PNG. | ScreenshotEditor, NativeRegionMask, CapturePrecision, StillExportRetry |
| Recording | Record full screen without a tray, pause and discard. Show an application window briefly inside a live read. Neither path publishes a file. | RecordingHotkey, RecordingPreparation, ManagedRecording, Mp4CodecIntegration |
| Workspaces | Replace an item under a palette command, reset collection filters and remove membership. Enter cannot copy the replacement until selected. History retains the card. | ContextPalette, ClipCollectionPanel, SpaceSearch |
| Privacy | Restore old and protected archives. Interrupt a read, truncate data and try a wrong password. Only a verified new profile may become visible. | ProtectedHistoryTransfer, HistoryArchiveProtected, PasswordProtection |
| Appearance | Change density, orientation and theme during selection, queue feedback or preview. Reduced motion shows the final state. Hit targets remain usable. | PanelDensityAndEffects, PanelRecycling, PanelMode |
| Transfer | Use two isolated histories, a temporary file, direct pairing and WebDAV. Exercise refusal, expired data, duplicate, full history, password retry and unknown upload outcome. | ClipExchange, LanExchange, [WebDAV over loopback HTTPS](../tests/linux/webdav/Program.cs) |

On Linux, run [`bash tests/linux/webdav-smoke.sh`](../tests/linux/webdav-smoke.sh) at the repository root. It starts Kestrel on IPv4 loopback and uses the production HTTP client. A first process must reject an unknown certificate before sending any HTTP request. A second process trusts its temporary certificate and must send exactly four requests. The server creates the encrypted object, rejects an overwrite, streams the original back in chunks and returns a redirect that the client must decline.

## Separate extensions

[Manual exchange](EXTENSIONS.md#manual-exchange) is available on request. The remaining extension proposals have separate acceptance criteria.

Evaluate file references and drag-and-drop first. Treat unavailable files as unavailable and never silently copy entire files into a profile. Browser and IDE adapters should send only explicitly selected content and minimal context. Define a narrow extension API with declared capabilities and cancellation before loading any external code.

Keep local language models and semantic indexing optional. Measure model size, cold start, index deletion, language coverage and offline behavior. A prototype must exclude private and deleted items and honor the same retention rules as search.

Design automatic device sync and the phone client as a separate opt-in product. Specify device enrollment, revocation, conflict resolution, deletion propagation, existing audited encryption libraries and recovery first. Validate on synthetic profiles before any real transfer. No cloud account, device enrollment, publication or remote traffic is implied by this local plan.
