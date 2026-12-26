using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A narrow match retains the same card and slot without notifying the view once per removal.</summary>
    [Theory]
    [InlineData(PanelViewMode.Cards)]
    [InlineData(PanelViewMode.Rows)]
    [InlineData(PanelViewMode.Preview)]
    public Task NarrowSearchReconcilesSlotsFocusAndSelection(PanelViewMode mode) =>
        WithPanelAsync(SampleCards(200), async (window, model, settings, platform, token) =>
        {
            settings.PanelViewMode = mode;
            await SettleLayoutAsync(window);
            Assert.Equal(200, model.FilteredItems.Count);
            model.SetQuickSelectActive(true);
            var oldFirst = model.ItemFromSlot(1);
            var kept = model.FilteredItems[1];
            model.SelectItem(kept);
            Assert.Same(kept, model.SelectedClip);
            var notifications = 0;
            model.FilteredItems.CollectionChanged += (_, change) =>
            {
                if (++notifications <= 2)
                {
                    Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Remove, change.Action);
                    Assert.Contains(kept, model.FilteredItems);
                }
            };
            window.KeyTextInput("synthetic 001");
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            Assert.Same(kept, Assert.Single(model.FilteredItems));
            Assert.Same(kept, model.SelectedClip);
            Assert.True(kept.IsSelected);
            Assert.Same(kept, model.ItemFromSlot(1));
            Assert.Equal(0, oldFirst!.SlotNumber);
            Assert.True(SearchBox(window).IsFocused);
            Assert.Equal(2, notifications);

            model.SearchText = string.Empty;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal(200, model.FilteredItems.Count);
            Assert.Same(oldFirst, model.ItemFromSlot(1));
            Assert.Same(kept, model.FilteredItems[1]);
            var beforeEmpty = notifications;
            model.SearchText = "absent";
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.Equal(1, notifications - beforeEmpty);
            Assert.True(model.IsEmpty);
            Assert.Null(model.SelectedClip);
            Assert.Null(model.ItemFromSlot(1));
            Assert.True(SearchBox(window).IsFocused);

            model.SearchText = string.Empty;
            await model.AwaitSearchAsync(token);
            await SettleLayoutAsync(window);
            Assert.False(model.IsEmpty);
            Assert.Equal(200, model.FilteredItems.Count);
            Assert.Same(oldFirst, model.ItemFromSlot(1));
            Assert.True(SearchBox(window).IsFocused);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Alternates highlighting on the same history and checks the first realized result for sparse and full pages.</summary>
    [Fact]
    public Task HighlightedSearchPairsKeepTheSameVisibleResults()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_SEARCH_SAMPLE_DIR");
        var extended = !string.IsNullOrEmpty(directory);
        var samples = SampleCards(extended ? 10_000 : 35);
        return WithPanelAsync(samples, async (window, model, settings, platform, token) =>
        {
            Assert.Equal(samples.Length, model.Items.Count);
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var measurements = new List<string> { "pair,shape,enabled,results_ms,frame_ms,clear_ms" };
            foreach (var shape in new[] { "narrow", "wide" })
            {
                var query = shape == "narrow" ? "synthetic 001" : "synthetic";
                var expected = samples.Where(item => item.Text!.Contains(query, StringComparison.Ordinal))
                    .Take(settings.PopupItemLimit).Select(item => item.Id).ToArray();
                for (var pair = 0; pair < (extended ? 100 : 1); pair++)
                {
                    for (var turn = 0; turn < 2; turn++)
                    {
                        var enabled = (pair + turn) % 2 == 0;
                        window.HidePanel();
                        settings.HighlightSearchMatches = enabled;
                        window.ShowPanel();
                        await SettleLayoutAsync(window);
                        Assert.True(SearchBox(window).IsFocused);
                        Assert.Empty(model.SearchText);
                        var start = Stopwatch.GetTimestamp();
                        window.KeyTextInput(query);
                        await model.AwaitSearchAsync(token);
                        var results = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        await SettleLayoutAsync(window);
                        using var frame = window.CaptureRenderedFrame();
                        var firstFrame = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        Assert.NotNull(frame);
                        Assert.Equal(expected, model.FilteredItems.Select(item => item.Id));
                        Assert.Equal(enabled, model.Highlights is not null);
                        Assert.Same(model.FilteredItems[0], cards.ContainerFromIndex(0)?.DataContext);
                        AssertVirtualized(cards);

                        SearchBox(window).SelectAll();
                        var clearStart = Stopwatch.GetTimestamp();
                        Press(window, Key.Back, PhysicalKey.Backspace);
                        await model.AwaitSearchAsync(token);
                        await SettleLayoutAsync(window);
                        using var cleared = window.CaptureRenderedFrame();
                        var clear = Stopwatch.GetElapsedTime(clearStart).TotalMilliseconds;
                        Assert.NotNull(cleared);
                        Assert.Null(model.Highlights);
                        Assert.Equal(Math.Min(samples.Length, settings.PopupItemLimit), model.FilteredItems.Count);
                        if (extended)
                        {
                            measurements.Add(FormattableString.Invariant(
                                $"{pair},{shape},{(enabled ? 1 : 0)},{results:F3},{firstFrame:F3},{clear:F3}"));
                        }
                    }
                }
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            if (extended)
            {
                await File.WriteAllLinesAsync(Path.Combine(directory!, "highlight-pairs.csv"), measurements, token);
            }
        }, budget: extended ? TimeSpan.FromMinutes(3) : null);
    }

    /// <summary>Measures input, search, publication and rendering for paired queries, clear and re-entry.</summary>
    [Fact]
    public Task PanelSearchTimingSeparatesInputAndRendering()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_SEARCH_SAMPLE_DIR");
        var extended = !string.IsNullOrEmpty(directory);
        var count = extended ? 100 : 1;
        return WithPanelAsync(SampleCards(extended ? 10_000 : 35), async (window, model, settings, platform, token) =>
        {
            Assert.Equal(extended ? 10_000 : 35, model.Items.Count);
            string[] operations = ["whole_query", "last_character", "clear", "reenter"];
            var measurementNames = operations.Concat(operations.Select(operation => "routed_" + operation));
            var ready = measurementNames.ToDictionary(operation => operation, _ => new List<double>());
            var rendered = measurementNames.ToDictionary(operation => operation, _ => new List<double>());
            var recovery = new List<string>
            {
                "pair,turn,adapter,before,narrow,after,containers_reused,templates_reused,buttons_reused," +
                "publication_to_background_ms,explicit_layout_ms,frame_capture_ms,publication_to_frame_ms," +
                "templates_same_clip,templates_rebound"
            };
            var stages = new List<string>
            {
                "pair,turn,operation,input_ms,before_routed_ms,routed_to_publication_ms,routed_to_results_ms,routed_to_frame_ms," +
                "query_notification_ms,requested_delay_ms,debounce_ms,worker_queue_ms,prepare_ms," +
                "capture_ms,capture_turns,capture_ui_queue_ms,capture_read_ms,match_ms,apply_ui_queue_ms,apply_ms,results_ms,frame_ms,gen0,gen2," +
                "enqueue_ms,worker_gc_pause_ms,pool_threads,pool_pending,pool_completed,gc_pause_ms,post_publication_gc_pause_ms"
            };
            var expectedUnfilteredCount = Math.Min(extended ? 10_000 : 35, settings.PopupItemLimit);
            var searchBox = SearchBox(window);
            var cards = window.FindControl<ItemsControl>("ClipsList")!;
            var routeStart = 0L;
            var queryNotification = 0L;
            window.AddHandler(InputElement.TextInputEvent, (_, _) => MarkRouteStart(), RoutingStrategies.Tunnel, true);
            window.AddHandler(InputElement.KeyDownEvent, (_, input) =>
            {
                if (input.Key == Key.Back)
                {
                    MarkRouteStart();
                }
            }, RoutingStrategies.Tunnel, true);
            model.PropertyChanged += (_, change) =>
            {
                if (change.PropertyName == nameof(MainViewModel.SearchText) && routeStart != 0 && queryNotification == 0)
                {
                    queryNotification = Stopwatch.GetTimestamp();
                }
            };

            // Alternate input adapters and query forms on the same window and data. Direct routing
            // leaves the normal TextBox handler intact while omitting the headless helper's job pump.
            for (var pair = 0; pair < count; pair++)
            {
                for (var turn = 0; turn < 4; turn++)
                {
                    var edit = (pair + turn) % 2;
                    var routed = (pair + turn / 2) % 2 != 0;
                    window.HidePanel();
                    window.ShowPanel();
                    await SettleLayoutAsync(window);
                    if (edit == 1)
                    {
                        window.KeyTextInput("synthetic 00");
                        await model.AwaitSearchAsync(token);
                        await SettleLayoutAsync(window);
                        Assert.True(model.FilteredItems.Count > 1);
                    }
                    var original = RealizedParts(cards);
                    var originalClips = original.ToDictionary(part => part.Root,
                        part => Assert.IsType<ClipItem>(part.Container.DataContext));
                    var narrowCount = 0;
                    await ObserveAsync(operations[edit], () => EnterText(edit == 0 ? "synthetic 001" : "1"));
                    Assert.Equal("synthetic 001", Assert.Single(model.FilteredItems).Text);

                    narrowCount = RealizedParts(cards).Length;
                    Assert.Equal(1, narrowCount);
                    searchBox.SelectAll();
                    await ObserveAsync("clear", ClearText);
                    Assert.Empty(model.SearchText);
                    Assert.Equal(expectedUnfilteredCount, model.FilteredItems.Count);
                    Assert.True(SearchBox(window).IsFocused);

                    await ObserveAsync("reenter", () => EnterText("synthetic 001"));
                    Assert.Equal("synthetic 001", Assert.Single(model.FilteredItems).Text);

                    /// <summary>Measures a real headless input action with timings from the corresponding search request.</summary>
                    async Task ObserveAsync(string operation, Action enterInput)
                    {
                        MainViewModel.SearchTiming? timing = null;
                        var publications = 0;
                        model.SearchTimingObserver = sample =>
                        {
                            timing = sample;
                            publications++;
                        };
                        routeStart = 0;
                        queryNotification = 0;
                        var gen0 = GC.CollectionCount(0);
                        var gen2 = GC.CollectionCount(2);
                        var pauseAtInput = GC.GetTotalPauseDuration();
                        var start = Stopwatch.GetTimestamp();
                        enterInput();
                        var input = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        await model.AwaitSearchAsync(token);
                        var results = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        model.SearchTimingObserver = null;
                        Assert.NotNull(timing);
                        Assert.Equal(1, publications);
                        var background = 0L;
                        var arranged = 0L;
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            background = Stopwatch.GetTimestamp();
                            window.UpdateLayout();
                            arranged = Stopwatch.GetTimestamp();
                        }, DispatcherPriority.Background);
                        // This includes pumping pending jobs and requesting a render tick. It is not a native frame timestamp.
                        using var frame = window.CaptureRenderedFrame();
                        var captured = Stopwatch.GetTimestamp();
                        var pauseAtFrame = GC.GetTotalPauseDuration();
                        var firstFrame = Stopwatch.GetElapsedTime(start, captured).TotalMilliseconds;
                        Assert.NotNull(frame);
                        Assert.Same(model.FilteredItems[0], cards.ContainerFromIndex(0)?.DataContext);
                        Assert.True(routeStart >= start);
                        Assert.True(queryNotification >= routeStart);
                        var name = routed ? "routed_" + operation : operation;
                        if (operation == "clear")
                        {
                            var restored = RealizedParts(cards);
                            var containers = restored.Count(part => original.Any(old => ReferenceEquals(old.Container, part.Container)));
                            var templates = restored.Count(part => original.Any(old => ReferenceEquals(old.Root, part.Root)));
                            var buttons = restored.Count(part => original.Any(old => ReferenceEquals(old.Button, part.Button)));
                            var same = restored.Count(part => originalClips.TryGetValue(part.Root, out var oldClip) &&
                                ReferenceEquals(oldClip, part.Container.DataContext));
                            Assert.True(background >= timing.PublishedAt && arranged >= background && captured >= arranged);
                            var dispatch = Stopwatch.GetElapsedTime(timing.PublishedAt, background).TotalMilliseconds;
                            var layout = Stopwatch.GetElapsedTime(background, arranged).TotalMilliseconds;
                            var render = Stopwatch.GetElapsedTime(arranged, captured).TotalMilliseconds;
                            var elapsed = Stopwatch.GetElapsedTime(timing.PublishedAt, captured).TotalMilliseconds;
                            recovery.Add(FormattableString.Invariant(
                                $"{pair},{turn},{name},{original.Length},{narrowCount},{restored.Length},{containers},{templates},{buttons},{dispatch:F3},{layout:F3},{render:F3},{elapsed:F3},{same},{templates - same}"));
                        }
                        ready[name].Add(results);
                        rendered[name].Add(firstFrame);
                        if (extended)
                        {
                            var beforeRoute = Stopwatch.GetElapsedTime(start, routeStart).TotalMilliseconds;
                            var publication = Stopwatch.GetElapsedTime(routeStart, timing.PublishedAt).TotalMilliseconds;
                            var notification = Stopwatch.GetElapsedTime(routeStart, queryNotification).TotalMilliseconds;
                            stages.Add(FormatSearchTiming(pair, turn, name, timing, input, beforeRoute,
                                publication, notification, results, firstFrame, GC.CollectionCount(0) - gen0, GC.CollectionCount(2) - gen2,
                                (pauseAtFrame - pauseAtInput).TotalMilliseconds, (pauseAtFrame - timing.PauseAtPublication).TotalMilliseconds));
                        }
                    }

                    /// <summary>Passes the same committed text through either headless input or the focused TextBox event route.</summary>
                    void EnterText(string text)
                    {
                        if (routed)
                        {
                            searchBox.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = text });
                        }
                        else
                        {
                            window.KeyTextInput(text);
                        }
                    }

                    /// <summary>Clears the selection with the same Backspace events through either input adapter.</summary>
                    void ClearText()
                    {
                        if (routed)
                        {
                            searchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back, PhysicalKey = PhysicalKey.Backspace });
                            searchBox.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.Back, PhysicalKey = PhysicalKey.Backspace });
                        }
                        else
                        {
                            Press(window, Key.Back, PhysicalKey.Backspace);
                        }
                    }
                }
            }
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            if (extended)
            {
                var summary = new List<string> { "operation,count,p50_ms,p95_ms,max_ms" };
                foreach (var operation in measurementNames)
                {
                    summary.Add(PanelLatency(operation + "_results", ready[operation]));
                    summary.Add(PanelLatency(operation + "_frame", rendered[operation]));
                }
                await File.WriteAllLinesAsync(Path.Combine(directory!, "search.csv"), summary, token);
                await File.WriteAllLinesAsync(Path.Combine(directory!, "search-stages.csv"), stages, token);
                await File.WriteAllLinesAsync(Path.Combine(directory!, "search-recovery.csv"), recovery, token);
            }

            /// <summary>Records arrival at the panel's input tunnel before the search field handles the event.</summary>
            void MarkRouteStart()
            {
                if (routeStart == 0)
                {
                    routeStart = Stopwatch.GetTimestamp();
                }
            }
        }, budget: extended ? TimeSpan.FromMinutes(3) : null);
    }

    /// <summary>Captures reference identities outside the measured interval, without retaining previous trials.</summary>
    private static (Control Container, Control Root, Button Button)[] RealizedParts(ItemsControl cards)
    {
        return cards.GetRealizedContainers().Select(container =>
        {
            var presenter = Assert.IsAssignableFrom<ContentPresenter>(container);
            var root = Assert.IsAssignableFrom<Control>(presenter.Child);
            var button = root.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("clip-reveal"));
            return (container, root, button);
        }).ToArray();
    }

    /// <summary>Formats one synthetic measurement with aggregate durations and no query or clipboard fields.</summary>
    private static string FormatSearchTiming(int pair, int turn, string operation, MainViewModel.SearchTiming timing,
        double input, double beforeRoute, double publication, double notification, double results, double firstFrame,
        int gen0, int gen2, double pause, double pauseAfterPublication) => string.Create(CultureInfo.InvariantCulture,
        $"{pair},{turn},{operation},{input:F3},{beforeRoute:F3},{publication:F3},{results - beforeRoute:F3},{firstFrame - beforeRoute:F3},{notification:F3},{timing.RequestedDelayMs:F3},{timing.DelayMs:F3},{timing.WorkerQueueMs:F3},{timing.PrepareMs:F3},{timing.CaptureMs:F3},{timing.CaptureTurns},{timing.CaptureQueueMs:F3},{timing.CaptureReadMs:F3},{timing.MatchMs:F3},{timing.ApplyQueueMs:F3},{timing.ApplyMs:F3},{results:F3},{firstFrame:F3},{gen0},{gen2},{timing.EnqueueMs:F3},{timing.WorkerPauseMs:F3},{timing.ThreadsAtQueue},{timing.PendingAtQueue},{timing.CompletedWhileQueued},{pause:F3},{pauseAfterPublication:F3}");

    /// <summary>Exercises the normal window lifecycle with fake native input, synthetic text, and actual Skia frames.</summary>
    [Fact]
    public Task PanelEnduranceMeasuredWithSyntheticClips()
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_ENDURANCE_DIR");
        var extended = !string.IsNullOrEmpty(output);
        var cycles = extended ? 10_000 : 6;
        return WithPanelAsync(SampleCards(extended ? 10_000 : 35), async (window, model, settings, platform, token) =>
        {
            settings.PanelDock = PanelDock.Bottom;
            var opens = new List<double>(cycles);
            var searches = new List<double>();
            var samples = new List<string> { "cycles,managed_bytes_after_gc,working_set_bytes,os_handles" };
            for (var index = 0; index < cycles; index++)
            {
                token.ThrowIfCancellationRequested();
                window.HidePanel();
                Assert.False(window.IsPanelOnScreen);
                Assert.False(platform.PanelVisible);
                if (extended && index % 1000 == 0)
                    samples.Add(PanelMemorySample(index));

                var start = Stopwatch.GetTimestamp();
                window.ShowPanel();
                await SettleLayoutAsync(window);
                using (var frame = window.CaptureRenderedFrame())
                {
                    Assert.NotNull(frame);
                }
                opens.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                Assert.True(window.IsPanelOnScreen);
                Assert.True(platform.PanelVisible);
                Assert.True(SearchBox(window).IsFocused);
                Assert.Empty(model.SearchText);

                if (index % 100 == 0)
                {
                    start = Stopwatch.GetTimestamp();
                    window.KeyTextInput("synthetic 001");
                    await model.AwaitSearchAsync(token);
                    await SettleLayoutAsync(window);
                    using var frame = window.CaptureRenderedFrame();
                    Assert.NotNull(frame);
                    searches.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    Assert.Equal("synthetic 001", Assert.Single(model.FilteredItems).Text);
                }
                if (index % 25 == 2)
                {
                    Press(window, Key.K, PhysicalKey.K, RawInputModifiers.Control);
                    Press(window, Key.Escape, PhysicalKey.Escape);
                    Assert.True(SearchBox(window).IsFocused);
                }
            }

            window.HidePanel();
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
            if (extended)
            {
                samples.Add(PanelMemorySample(cycles));
                samples.Add("operation,count,p50_ms,p95_ms,max_ms");
                samples.Add(PanelLatency("open", opens));
                samples.Add(PanelLatency("search", searches));
                await File.WriteAllLinesAsync(Path.Combine(output!, "panel-endurance.csv"), samples, token);
            }
        }, budget: extended ? TimeSpan.FromMinutes(15) : null);
    }

    /// <summary>Samples live managed bytes only at checkpoints, outside the measured open and search paths.</summary>
    private static string PanelMemorySample(int index)
    {
        var retained = GC.GetTotalMemory(forceFullCollection: true);
        using var process = Process.GetCurrentProcess();
        return string.Create(CultureInfo.InvariantCulture, $"{index},{retained},{process.WorkingSet64},{process.HandleCount}");
    }

    /// <summary>Reports nearest-rank percentiles. Includes the wait for the UI thread and a rendered frame.</summary>
    private static string PanelLatency(string name, List<double> samples)
    {
        samples.Sort();
        return string.Create(CultureInfo.InvariantCulture,
            $"{name},{samples.Count},{samples[(samples.Count - 1) / 2]:F3},{samples[(int)Math.Ceiling(samples.Count * 0.95) - 1]:F3},{samples[^1]:F3}");
    }
}
