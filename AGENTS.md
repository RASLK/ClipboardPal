# Working on ClipboardPal

ClipboardPal is a local clipboard manager for Windows, macOS and Linux. Read the [user guide](README.md) and [dependency map](docs/ARCHITECTURE.md) before changing an unfamiliar path. Check existing tracked and untracked changes. Preserve work already present in the checkout.

## Find the owner

| If changing | Start here | Verification focus |
| --- | --- | --- |
| Launch and repeated commands | `Program.cs`, `Platform/DesktopActivation.cs`, `App.axaml.cs` | `DesktopActivationTests`, profile ownership, command deadlines, shutdown, no unsolicited UI |
| Panel, focus, shortcuts | `MainWindow*.cs`, `Platform/SharpHookHotkeyService.cs`, `Platform/PlatformPasteService.cs` | `PanelInteractionTests`, `PasteHotkeyTests`, `PasteDispatchTests`, native focus when authorized |
| Responsive panel and recycled cards | `ClipItemsControl.cs`, `MainWindow.axaml`, `MainWindow.axaml.cs`, `MainWindow.Modes.cs` | `PanelRecyclingTests`, `PanelModeTests`, `NamedQueueHeaderFitsLocalizedTabs`, `PanelEnduranceTests`, old pointer releases, draft isolation, thumbnails, scrolling and logical children |
| Collections, drafts and comparison | `MainViewModel.Search*.cs`, `MainViewModel.SavedSearch.cs`, `SavedSearchStore.cs`, `TextActions*.cs`, `TextComparison*.cs`, `ClipTemplate*.cs` | Per-space filters, global preferences, local drafts, cancellation, no automatic publication |
| Image comparison | `MainWindow.ImageComparison.cs`, `ImageComparisonWindow*`, `ImageComparisonLoader.cs`, `ImageComparison.cs`, `HistoryArchive.Png.cs` | `ImageComparison*`, `HistoryArchive*`, mark order with and without OCR, one-pixel map, format limits, exclusion, shutdown, no paste |
| Search result updates | `MainViewModel.Search*.cs`, `ClipItemsControl.cs` | `SearchSnapshotReuseTests.cs`, `PanelSearchRangeTests.cs`, `HiddenPanelRetentionTests.cs`, `PanelEnduranceTests.cs`, range indices, focused editor eviction, waiters and hidden cards |
| Manual collections | `MainWindow.SavedSearch.cs`, `ClipCollectionsWindow*`, `MainViewModel.ClipCollections.cs`, `ClipListStore*.cs` | `ClipCollectionPanel`, `CollectionScope`, `ClipCollectionsWindowTests`, `ClipListStoreTests`, membership versus history deletion and v1/v2 round trips |
| Named queues | `MainViewModel.NamedQueue.cs`, `NamedQueueOrder.cs`, `MainWindow.Commands.cs`, `MainWindow.axaml.cs` | `NamedQueue*`, `HistoryArchiveListsTests`, `LibraryShutdownTests`, hidden positions, dispatch outcome, list conflicts and pending writes at quit |
| Field-by-field paste | `MainViewModel.FieldPaste.cs`, `MainWindow.FieldPaste.cs`, `FieldPasteView*`, `Platform/PasteWindowIdentity.cs`, `Platform/FieldClipboardReceipt.cs` | `FieldPaste*`, `FieldClipboardReceiptTests`, `PasteWindowIdentityTests`, `WindowsPasteFocusTests`, `X11FieldFocusTests`, actual window vs current field, input ownership, external edits, clear, shutdown and rapid reopening |
| Search highlights | `MainViewModel.Highlights.cs`, `SearchHighlights.cs`, `SearchHitTextBlock.cs`, `MainWindow.Modes.cs` | `SearchHighlightTests.cs`, `PanelHighlightTests.cs`, `HighlightedSearchPairsKeepTheSameVisibleResults`, exact result order, glyphs, cancellation and truncation |
| Local spelling suggestions | `MainViewModel.Corrections.cs`, `MainViewModel.Search*.cs`, `SpellingSuggestion.cs`, `MainWindow.Tools.cs` | `SearchCorrectionTests`, `SpellingSuggestionTests`, `PanelCorrectionTests`, stale responses, excluded sources, queue order and explicit confirmation |
| Multi-region screenshot OCR | `OcrReviewDraft.cs`, `OcrReviewWindow*`, `OcrRegionsView*`, `OcrRegionCanvas*`, `OcrRegionPlan.cs`, `Platform/OcrRegionImage.cs`, `Platform/Ocr/OcrProcess.cs` | `OcrRegion*`, `OcrWorkerOutputTests`, `CaptureWorkflowTests`, `ScreenshotEditorTests`. Use the marked PNG, check the last mask pixel, publication and cancellation. Wait for the committed frame via `CaptureLayout.ResizeAsync` before testing input after a resize. |
| Capture confirmation | `CaptureClipboardWrite.cs`, `Platform/ClipboardWriteGate.cs`, `OcrReviewWindow.axaml.cs` | `OcrReviewTests`, `ClipboardPublicationTests`, late receipts, retry after rejection and cancellation |
| Card deletion, undo and tray clearing | `MainWindow.HistoryClear.cs`, `MainWindow.Tools.cs`, `MainWindow.axaml.cs`, `MainViewModel.HistoryActions.cs`, `MainViewModel.Search.cs`, `MainViewModel.FieldPaste.cs`, `HistoryStore.cs` | `PanelClearConfirmation`, `PanelUndo`, `HistoryUndo`, `FilteredUndo`, `RetiredMarks`, `RetiredClipDelivery`, `FieldPaste`, `HistoryClearRecovery`. Exercise both arrival orders for a delayed native receipt, a hidden panel, changed scope and failed storage. |
| Clearing history in Settings | `HistoryClearWindow*`, `SettingsWindow.Storage.cs`, `SettingsViewModel.cs`, `HistoryClearPreview.cs`, `MainViewModel.Persistence.cs`, `HistoryStore.cs` | `HistoryClear`, `HistorySafety`, `HistoryStorageUsage`, `SettingsStorageUsage`. Check cancellation, slot order, concurrent captures, missing PNGs, failed replacement, cleanup retry and reopened settings. |
| History transfers | `SettingsWindow.Archive.cs`, `MainViewModel.Persistence.cs`, `HistoryArchive*.cs` | `HistoryArchiveTests`, `HistoryTransfer`, `HistorySnapshotTests`, decode failures, immutable snapshots, no live overwrite |
| Screen capture or export | `ScreenshotOverlayWindow*.cs`, `Platform/Capture*.cs`, `RegionRecording.cs`, `AnimatedWebP.cs`, `AnimatedGif.cs`, `Mp4Encoder.cs`, `FrameBurst.cs` | `CapturePrecisionConstraintTests`, `CaptureWorkflowTests`, `ScreenshotEditorTests`, `DesktopScreenshotTests`, `CaptureExportTests`, `AnimatedGifTests`, `FrameBurstTests`, `CaptureLoupeTests`, `Mp4` |
| Burst review and trimming | `ScreenshotOverlayWindow.BurstStrip.cs`, `BurstStripSession.cs`, `BurstStripView*`, `Platform/Burst*.cs`, `FrameBurst.cs` | `CaptureWorkflowTests.BurstStrip*`, `BurstStripViewTests`, `BurstPreviewTests`, `BurstExportTests`, `BurstMp4IntegrationTests`. Check repeated Escape, pending resize, fractional masked edges, retained frames on retry and cancellation before publication. |
| OCR or history | `Platform/PlatformOcrService.cs`, `Services/HistoryStore.cs`, `ViewModels/MainViewModel*.cs` | Cancellation, stale results, recovery, clear ordering, isolated profile |
| Settings and themes | `SettingsWindow.axaml`, `SettingsViewModel.cs`, `Models/AppSettings.cs`, `App.axaml`, `Themes/` | `SettingsInteractionTests`, `SettingsLocalizationTests`, reset, reopen and compact layouts |
| Settings recovery | `Services/SettingsService.cs`, `App.axaml.cs`, `ProfileRecovery.cs` | `SettingsRecoveryTests`, `ProfileRecoveryUiTests`, preservation of existing files, no hooks or retention work on unreadable profiles |
| Motion and status indicators | `Themes/ThemeScene.cs`, `Themes/ThemeGlyph.cs`, `FeedbackFlashView.axaml`, `Platform/FeedbackOverlayService.cs`, `RecordingCountdownView.axaml`, `Platform/RecordingIndicator.cs`, `Platform/TrayFeedbackService.cs` | `FeedbackRenderTests`, `FeedbackBurstTests`, `RecordingIndicatorTests`, `TrayThemeTests`, `ViewerSaveTests`, hidden panel, reduced motion and system theme changes |
| Memory and previews | `ClipThumbnail.cs`, `Services/LinkPreviewService.cs` | `ThumbnailTests`, `PanelResourceTests`, matched before/after inputs |
| Release packaging | `.github/workflows/`, `packaging/`, `ClipboardPal.App.csproj` | Verify executable, models, target architecture and checksums locally. Publishing is a separate action. |

Paths above are relative to `src/ClipboardPal.App`, `src/ClipboardPal.Core` or the repository root. Tests live under `tests/ClipboardPal.Tests`.

## Build and test

Read [the eight release goals](docs/RELEASE-GOALS.ru.md) and [the acceptance matrix](docs/WORKFLOWS.md#release-acceptance-for-21). The [release procedure](docs/RELEASE.md) distinguishes PR artifacts, manual rehearsal and publication. Keep the local test profile isolated. Use loopback and an in-memory WebDAV handler in transfer tests. Never pair a real machine or enter production credentials.

For the [manual exchange](docs/EXTENSIONS.md#manual-exchange) start with `MainWindow.Exchange.cs`, `ClipExchangeWindow*`, `ClipExchange.cs`, `LanExchange.cs`, `WebDavExchange.cs` and `MainViewModel.Exchange.cs`. Keep incoming content outside history until reviewed. For protected backups check v1/v2 readability, v3 stream completion and that restored profiles start with monitoring disabled.

Use a new empty directory for each media fixture. Set `CLIPBOARDPAL_PANEL_EFFECTS_DIR` for the synthetic panel frames and `CLIPBOARDPAL_EDITOR_RENDER_DIR` for the four editor views. Review rendered text and all hit targets before regenerating README media.

Use the stable .NET 10 SDK selected by [global.json](global.json). From the repository root run the relevant suite first, then both configurations for shared behavior.

```sh
dotnet --version
dotnet test ClipboardPal.sln -c Debug --filter 'FullyQualifiedName~CaptureWorkflowTests'
dotnet test ClipboardPal.sln -c Debug
dotnet test ClipboardPal.sln -c Release
git diff --check
```

Check that tests ran, report failures and platform skips, and distinguish a successful cross-build from a native run. For desktop checks use [the platform procedures](docs/QUALITY.ru.md). CI runs on pull requests. Creating a tag or pushing a release branch may publish artifacts.

Headless UI tests share the non-parallel `Feedback rendering` collection. Use `HeadlessTestHost.For<TApplication>()` and await `session.Dispatch<bool>(async () => { … return true; }, token)`. Avalonia owns the assembly dispatcher. Each dispatch constructs a new application with its own resources under `PerTest` isolation. Do not start a desktop lifetime, dispose the shared worker, or rely on state left by an earlier case. Close windows and release services in the callback. Use `HeadlessTestHostTests` to check repeated isolation and failure propagation.

Use `CLIPBOARDPAL_TEST_FFMPEG` and `CLIPBOARDPAL_TEST_FFPROBE` only with trusted absolute executable paths for the synthetic codec suite. The application uses a separate setting, `CLIPBOARDPAL_FFMPEG`. The long panel test uses `CLIPBOARDPAL_ENDURANCE_DIR` for aggregate measurements. Set `CLIPBOARDPAL_SEARCH_SAMPLE_DIR` for the two extended panel search measurements. Use `CLIPBOARDPAL_CORRECTION_SAMPLE_DIR` separately to measure one-character searches, empty results and OCR filters with spelling suggestions on and off. Set `CLIPBOARDPAL_COMPARE_SAMPLE_DIR` for the optional Retina PNG pair timing and memory sample. Use a fresh empty scratch directory for each run. See [workflow criteria](docs/WORKFLOWS.md) before extending a feature.

Set `CLIPBOARDPAL_HISTORY_SAMPLE_DIR` to an empty scratch directory only when running `HistoryUndoBulkMeasurement` in Release. The CSV measures synchronous model operations and notifications for synthetic history. Disk persistence and rendered frames require separate measurements.

## Boundaries that matter

- Keep Core independent of Avalonia. Use the existing platform abstractions and register lifetimes in `App.axaml.cs`. Keep source, identifiers and comments in English. Use English XML summaries for methods and constructors. Explain non-obvious resource ownership and timing.
- Supply UI text in English, Russian, German, French, Chinese and Japanese via `LocalizationService*.cs`. Keep placeholder indexes compatible. Preserve serialized enum names and existing user defaults.
- Use synthetic content. The test module chooses a temporary profile before `AppDataPaths.Root` is read. A different profile does **not** isolate the system clipboard, global hooks or screen. Do not run interactive automation during someone's work without explicit permission.
- Never put user clipboard contents, captured frames, recognized text, profile paths or secrets in diagnostics, tests or documentation. Avoid reading real profiles when a fixture suffices.
- A capture session has one owner. Cancel superseded work and await cleanup. Release native images, streams, timers and event subscriptions. Keep delayed work from writing to a new session or targeting another application.
- Never replace unreadable history with an empty list. Preserve clipboard ownership checks, safe local file replacement and user-selected focus.
- Preserve the existing release triggers and run local checks without pushing, tagging, installing or publishing unless explicitly asked.
