import Darwin
import Foundation
#if !SOAK_MONITOR_TESTS
import AppKit
import CoreGraphics
import os

// Run in an idle, unlocked session with Accessibility permission for the test runner.
// Compile with swiftc so this executable can also act as the second test application.
// See docs/QUALITY.ru.md for the commands.
// Only the isolated child receives AX actions and Escape. No global clicks or screen capture.
let arguments = Array(CommandLine.arguments.dropFirst())
let soak = arguments.count == 3 && Array(arguments.dropFirst()) == ["--soak-72h", "--isolated-session"]
let sourceWindow = arguments == ["--source-window"]
guard !CommandLine.arguments[0].hasSuffix(".swift"), let targetPath = arguments.first,
      sourceWindow || (!targetPath.hasPrefix("--") && (arguments.count == 1 || soak)) else {
    print("Usage: HiddenPanel <ClipboardPal executable> [--soak-72h --isolated-session]")
    exit(2)
}
if !sourceWindow {
    var isDirectory: ObjCBool = false
    let files = FileManager.default
    guard files.fileExists(atPath: targetPath, isDirectory: &isDirectory), !isDirectory.boolValue,
          files.isExecutableFile(atPath: targetPath) else {
        print("Pass the path to an executable ClipboardPal file.")
        exit(2)
    }
}
let soakSettings: Data?
if soak {
    let settings = URL(fileURLWithPath: #filePath).deletingLastPathComponent()
        .appendingPathComponent("HiddenPanelSoak.settings.json")
    do {
        soakSettings = try Data(contentsOf: settings)
    } catch {
        print("Could not read HiddenPanelSoak.settings.json beside the compiled Swift source.")
        exit(2)
    }
} else {
    soakSettings = nil
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let display = CGDisplayBounds(CGMainDisplayID())
// Cover the lower band with our own fixture. Never click through to an unrelated application.
let usable = NSScreen.screens.first?.visibleFrame ?? display
let band = usable.intersection(NSRect(x: 0, y: 0, width: display.width, height: 296)).insetBy(dx: 14, dy: 14)
guard band.width > 300, band.height > 70 else {
    print("The main screen does not have enough unobstructed space for the fixture.")
    exit(2)
}
let fixture = NSWindow(contentRect: band, styleMask: [.titled], backing: .buffered, defer: false)
fixture.title = "ClipboardPal focus test"

/// Activates the test app and makes its fixture window the keyboard target
@MainActor func takeFocus() {
    fixture.makeKeyAndOrderFront(nil)
    app.activate(ignoringOtherApps: true)
}

// An independent source app lets the test switch to a *different* app after opening.
if sourceWindow {
    fixture.title = "ClipboardPal source window"
    fixture.center()
    DispatchQueue.main.async { takeFocus() }
    DispatchQueue.main.asyncAfter(deadline: .now() + 15) { exit(0) }
    app.run()
    exit(0)
}

guard AXIsProcessTrusted(), CGPreflightPostEventAccess() else {
    print("Accessibility permission is required for the test runner.")
    exit(2)
}

/// Polls until the condition succeeds, observation must stop, or the deadline passes.
@MainActor func waitUntil(_ condition: () -> Bool, seconds: TimeInterval = 4,
                          canContinue: () -> Bool = { true }) async -> Bool {
    let deadline = ContinuousClock.now + .seconds(seconds)
    while canContinue() {
        if condition() { return canContinue() }
        if ContinuousClock.now >= deadline { return false }
        try? await Task.sleep(nanoseconds: 50_000_000)
    }
    return false
}

/// Reads an Accessibility attribute, leaving absent or unreadable values as nil
func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    AXUIElementCopyAttributeValue(element, name as CFString, &value)
    return value
}

/// Reads a node's Accessibility children and treats an unavailable list as empty
func children(_ element: AXUIElement) -> [AXUIElement] {
    attribute(element, "AXChildren") as? [AXUIElement] ?? []
}
#endif

/// Keeps only the first, last and highest available value for each resource.
struct ResourceMetric {
    private var count = 0
    private var first: UInt64 = 0
    private var last: UInt64 = 0
    private var peak: UInt64 = 0

    /// Updates the aggregate without retaining individual samples.
    mutating func record(_ value: UInt64) {
        if count == 0 { first = value }
        last = value
        peak = max(peak, value)
        count += 1
    }

    var summary: String {
        count == 0 ? "n/a" : "first=\(first) last=\(last) peak=\(peak) available=\(count)"
    }
}

/// Distinguishes a visible obstruction from a failed window-server query.
enum HiddenBandCheck {
    case clear(windowCount: Int)
    case obstructed
    case unavailable
}

/// Runs the isolated cycle at fixed minute intervals and rejects an interrupted session.
@MainActor func runSoak(pid: Int32, isRunning: () -> Bool, fixtureIsFocused: () -> Bool,
                        inspectHiddenBand: () -> HiddenBandCheck, interruption: () -> String?,
                        continuous: () -> ContinuousClock.Instant = { .now },
                        awake: () -> SuspendingClock.Instant = { .now },
                        sleepUntil: (ContinuousClock.Instant) async throws -> Void = { try await ContinuousClock().sleep(until: $0) },
                        report: (String) -> Void = { print($0) },
                        cycle: () async throws -> Int32) async throws -> Int32 {
    let start = continuous()
    let awakeStart = awake()
    let end = start + .seconds(72 * 60 * 60)
    let interval = Duration.seconds(60)
    var nextCycle = start
    var lastCheck = start
    var cycles = 0
    var rss = ResourceMetric()
    var cpu = ResourceMetric()
    var windows = ResourceMetric()
    var openFiles = ResourceMetric()
    var samples = 0
    var descriptors = [proc_fdinfo](repeating: proc_fdinfo(), count: 4_096)
    /// Samples process resources after a verified window query; unavailable counters are omitted.
    func sample(windowCount: Int) {
        samples += 1
        var task = proc_taskinfo()
        let size = Int32(MemoryLayout<proc_taskinfo>.size)
        if proc_pidinfo(pid, PROC_PIDTASKINFO, 0, &task, size) == size {
            rss.record(task.pti_resident_size)
            cpu.record((task.pti_total_user + task.pti_total_system) / 1_000_000)
        }
        windows.record(UInt64(windowCount))
        // A full buffer may be truncated. Report that sample as unavailable.
        descriptors.withUnsafeMutableBytes { buffer in
            let size = proc_pidinfo(pid, PROC_PIDLISTFDS, 0, buffer.baseAddress, Int32(buffer.count))
            let stride = Int32(MemoryLayout<proc_fdinfo>.stride)
            if size > 0 && size < buffer.count && size % stride == 0 {
                openFiles.record(UInt64(size / stride))
            }
        }
    }
    defer {
        report("Soak elapsed_seconds=\(start.duration(to: continuous()).components.seconds) cycles=\(cycles) samples=\(samples)")
        report("rss_bytes \(rss.summary), cpu_ms \(cpu.summary), windows \(windows.summary), open_fds \(openFiles.summary)")
    }
    /// Reports why observation stopped and returns the runner's failure status.
    func incomplete(_ reason: String, status: Int32 = 2) -> Int32 {
        report("72-hour soak incomplete. \(reason)")
        return status
    }
    /// Checks process lifetime, focus, sleep and the schedule during a quiet interval.
    func continuityError(at now: ContinuousClock.Instant) -> String? {
        if let reason = interruption() { return reason }
        if !isRunning() { return "ClipboardPal exited unexpectedly." }
        if !fixtureIsFocused() { return "The fixture lost foreground focus." }
        if start.duration(to: now) - awakeStart.duration(to: awake()) > .seconds(1) {
            return "The system slept during observation."
        }
        // A stall can fit entirely between consecutive minute boundaries.
        if lastCheck.duration(to: now) > .seconds(15) {
            return "Window checks were suspended for over 15 seconds."
        }
        return nil
    }

    while true {
        let now = continuous()
        if let reason = continuityError(at: now) { return incomplete(reason) }
        lastCheck = now
        let windowCount: Int
        switch inspectHiddenBand() {
        case .clear(let count): windowCount = count
        case .obstructed: return incomplete("A window obstructed the fixture while the panel should be hidden.", status: 1)
        case .unavailable: return incomplete("Could not verify hidden windows with WindowServer.")
        }
        if now >= end {
            guard nextCycle == end, cycles == 4_320 else { return incomplete("A scheduled cycle did not run.") }
            sample(windowCount: windowCount)
            if let reason = continuityError(at: continuous()) { return incomplete(reason) }
            return 0
        }
        if cycles == 0 { sample(windowCount: windowCount) }
        if now >= nextCycle {
            let result = try await cycle()
            if let reason = interruption() { return incomplete(reason) }
            if result != 0 { return incomplete("Opening, dismissal or fixture validation failed.", status: result) }
            cycles += 1
            switch inspectHiddenBand() {
            case .clear(let count): sample(windowCount: count)
            case .obstructed: return incomplete("A window obstructed the fixture after dismissal.", status: 1)
            case .unavailable: return incomplete("Could not verify hidden windows after dismissal.")
            }
            nextCycle += interval
        }
        // A fast cycle already checked the band at dismissal. Avoid a third check on the same tick.
        try await sleepUntil(min(nextCycle, now + .seconds(1)))
    }
}

#if !SOAK_MONITOR_TESTS
/// Launches an isolated ClipboardPal child and checks background startup, tray reopen, and panel dismissal
@MainActor func run() async throws -> Int32 {
    /// Confirms that the fixture still owns the foreground and its key window.
    func fixtureIsFocused() -> Bool {
        fixture.isKeyWindow && app.isActive && NSWorkspace.shared.frontmostApplication?.processIdentifier == getpid()
    }
    takeFocus()
    guard await waitUntil({ soak ? fixtureIsFocused() : fixture.isKeyWindow && app.isActive }) else {
        print("The focus test needs an idle, unlocked desktop.")
        return 2
    }
    let files = FileManager.default
    let profile = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try files.createDirectory(at: profile, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
    var source = Process()
    let runner = URL(fileURLWithPath: CommandLine.arguments[0])
    /// Bounds the wait for one of the processes launched by this runner.
    func waitForExit(_ process: Process, timeout: Duration) async -> Bool {
        let deadline = ContinuousClock.now + timeout
        while process.isRunning && ContinuousClock.now < deadline {
            try? await ContinuousClock().sleep(until: min(deadline, ContinuousClock.now + .milliseconds(20)))
        }
        return !process.isRunning
    }
    /// Starts a separate fixture process so the panel can lose focus to another application.
    func startSource() async throws {
        if source.isRunning {
            source.terminate()
            guard await waitForExit(source, timeout: .seconds(2)) else {
                print("The previous source fixture did not exit after termination was requested.")
                throw CocoaError(.executableLoad)
            }
        }
        source = Process()
        source.executableURL = runner
        source.arguments = ["--source-window"]
        try source.run()
    }
    let target = Process()
    var targetStarted = false
    /// Stops the owned child processes and deletes the isolated profile after ClipboardPal exits.
    func cleanup() async -> Bool {
        defer { fixture.orderOut(nil) }
        if source.isRunning { source.terminate() }
        var cleanExit = true
        if target.isRunning {
            if soak {
                let application = NSRunningApplication(processIdentifier: target.processIdentifier)
                // Allow the app to drain its bounded shutdown steps before escalating.
                let requestedAt = ContinuousClock.now
                let quitRequested = application?.terminate() == true
                let exited = quitRequested ? await waitForExit(target, timeout: .seconds(50)) : false
                if !exited {
                    cleanExit = false
                    print("ClipboardPal did not complete graceful shutdown.")
                    if target.isRunning {
                        print("Requesting forced termination of the isolated child.")
                        if application?.forceTerminate() != true && target.isRunning { target.terminate() }
                    }
                } else if requestedAt.duration(to: ContinuousClock.now) >= .seconds(5) {
                    // The app watchdog can also exit with code zero after this threshold.
                    print("ClipboardPal exited after five seconds or more. The exit code cannot confirm graceful shutdown.")
                    cleanExit = false
                }
            } else {
                target.terminate()
            }
        } else if targetStarted && soak {
            print("ClipboardPal exited before the runner could request shutdown.")
            cleanExit = false
        }
        if !(await waitForExit(source, timeout: .seconds(2))) {
            print("The source fixture did not exit after termination was requested.")
            cleanExit = false
        }
        guard await waitForExit(target, timeout: .seconds(2)) else {
            print("The isolated ClipboardPal child is still running. Its profile was retained.")
            return false
        }
        if targetStarted && soak && (target.terminationReason != .exit || target.terminationStatus != 0) {
            print("ClipboardPal did not exit normally.")
            cleanExit = false
        }
        do {
            try files.removeItem(at: profile)
        } catch {
            print("Could not remove the isolated test profile.")
            return false
        }
        return cleanExit
    }
    let settings = """
    {"SchemaVersion":3,"ClipboardMonitoringEnabled":false,"PermissionClipboardRead":false,
     "ShowTrayIcon":true,"HidePopupOnOutsideClick":true,"KeepWindowOnTop":true,
     "PanelHeight":296,"PanelDock":"bottom","OpenAtPointer":false,"HotEdgeEnabled":false}
    """
    target.executableURL = URL(fileURLWithPath: targetPath)
    var environment = soak ? ["TMPDIR": profile.path] : ProcessInfo.processInfo.environment
    environment["CLIPBOARDPAL_DATA_DIR"] = profile.path
    environment["HOME"] = profile.path
    target.environment = environment
    if soak {
        target.standardOutput = FileHandle.nullDevice
        target.standardError = FileHandle.nullDevice
    }

    let cancelled = OSAllocatedUnfairLock(initialState: false)
    var sessionInterruption: String?
    var observing = soak
    var cycling = false
    /// Reports cancellation first, followed by any loss of the observed session.
    func interruption() -> String? {
        cancelled.withLock { $0 } ? "The soak was cancelled." : sessionInterruption
    }
    /// Stops Accessibility waits as soon as the soak is cancelled or its child or session is lost.
    func canContinue() -> Bool {
        !soak || (interruption() == nil && target.isRunning)
    }

    let workspace = NSWorkspace.shared.notificationCenter
    let sleepObservers = soak ? [NSWorkspace.willSleepNotification, NSWorkspace.screensDidSleepNotification,
                               NSWorkspace.sessionDidResignActiveNotification].map { name in
        workspace.addObserver(forName: name, object: nil, queue: .main) { _ in
            MainActor.assumeIsolated {
                if observing { sessionInterruption = "The desktop session slept or became inactive." }
            }
        }
    } : []
    let activationObserver = soak ? workspace.addObserver(forName: NSWorkspace.didActivateApplicationNotification,
                                                          object: nil, queue: .main) { event in
        let activated = (event.userInfo?[NSWorkspace.applicationUserInfoKey] as? NSRunningApplication)?.processIdentifier
        MainActor.assumeIsolated {
            if observing && activated != getpid() && !(cycling && activated == target.processIdentifier) {
                sessionInterruption = "Foreground activation left the expected application."
            }
        }
    } : nil
    let keyObserver = soak ? NotificationCenter.default.addObserver(forName: NSWindow.didResignKeyNotification,
                                                                    object: fixture, queue: .main) { _ in
        MainActor.assumeIsolated {
            if observing && !cycling { sessionInterruption = "The fixture lost its key window while the panel was hidden." }
        }
    } : nil
    defer {
        for observer in sleepObservers { workspace.removeObserver(observer) }
        if let activationObserver { workspace.removeObserver(activationObserver) }
        if let keyObserver { NotificationCenter.default.removeObserver(keyObserver) }
    }

    do {
        try (soakSettings ?? Data(settings.utf8)).write(to: profile.appendingPathComponent("settings.json"))
        try target.run()
    } catch {
        observing = false
        _ = await cleanup()
        throw error
    }
    targetStarted = true
    // Install cancellation after spawning so the child inherits normal signal handling.
    let signals: [(Int32, sig_t?, any DispatchSourceSignal)] = soak ? [SIGINT, SIGTERM].map { number in
        let previous = signal(number, SIG_IGN)
        let handler = DispatchSource.makeSignalSource(signal: number, queue: .global())
        handler.setEventHandler { cancelled.withLock { $0 = true } }
        handler.resume()
        return (number, previous, handler)
    } : []
    defer {
        for (number, previous, handler) in signals {
            handler.cancel()
            signal(number, previous)
        }
    }
    let pid = target.processIdentifier

    /// Performs the startup and dismissal checks while the runner owns the child.
    func checkTarget() async throws -> Int32 {
        let client = AXUIElementCreateApplication(pid)
        AXUIElementSetMessagingTimeout(client, 0.4)

        /// Checks the native hit-test destination across the former panel area without generating desktop input.
        func fixtureOwnsBand() -> Bool {
            for column in 0...6 {
                for row in 0...2 {
                    let x = band.minX + 8 + (band.width - 16) * CGFloat(column) / 6
                    let y = band.minY + 8 + (band.height - 16) * CGFloat(row) / 2
                    let recipient = NSWindow.windowNumber(at: NSPoint(x: x, y: y), belowWindowWithWindowNumber: 0)
                    guard recipient == fixture.windowNumber else { return false }
                }
            }
            return true
        }

        /// Collects the isolated child's windows, including windows that are offscreen.
        func targetWindows() -> [[String: Any]]? {
            (CGWindowListCopyWindowInfo([.optionAll, .excludeDesktopElements],
                                        kCGNullWindowID) as? [[String: Any]])?.filter {
                $0[kCGWindowOwnerPID as String] as? Int32 == pid
            }
        }

        /// Finds the child's ordered panel in a WindowServer snapshot, independent of its position.
        func orderedPanel(in windows: [[String: Any]]) -> Int? {
            for window in windows {
                if window[kCGWindowIsOnscreen as String] as? Bool == true,
                   let bounds = window[kCGWindowBounds as String] as? [String: CGFloat],
                   bounds["Height"] == 296, (bounds["Width"] ?? 0) > 250 {
                    return window[kCGWindowNumber as String] as? Int
                }
            }
            return nil
        }

        /// Finds the child's ordered panel during the active open and dismissal checks.
        func orderedPanel() -> Int? { orderedPanel(in: targetWindows() ?? []) }

        /// Checks the quiet interval and discards the temporary WindowServer objects before returning.
        func inspectHiddenBand() -> HiddenBandCheck {
            autoreleasepool {
                guard let windows = targetWindows() else { return .unavailable }
                guard orderedPanel(in: windows) == nil, fixtureOwnsBand() else { return .obstructed }
                return .clear(windowCount: windows.count)
            }
        }

        /// Uses the child's Accessibility menu-bar extras to locate its tray icon.
        func trayIcon() -> AXUIElement? {
            guard let menuBar = attribute(client, "AXExtrasMenuBar"),
                  CFGetTypeID(menuBar) == AXUIElementGetTypeID() else { return nil }
            return children(menuBar as! AXUIElement).first
        }

        guard await waitUntil({ trayIcon() != nil }, canContinue: canContinue) else {
            print(interruption() ?? "Tray unavailable.")
            return 2
        }
        try await Task.sleep(nanoseconds: 500_000_000)
        if let reason = interruption() {
            print(reason)
            return 2
        }
        var failed = false
        if NSWorkspace.shared.frontmostApplication?.processIdentifier == pid {
            print("Background launch took foreground activation.")
            failed = true
        }
        if orderedPanel() != nil {
            print("Background launch left the panel ordered in.")
            failed = true
        }
        if !fixtureOwnsBand() || (soak ? !fixtureIsFocused() : (!fixture.isKeyWindow || !app.isActive)) {
            print("Background startup left the lower band covered or changed foreground focus.")
            return 1
        }
        /// Exercises the tray action and one dismissal, then checks the exposed fixture.
        func exercise(_ dismiss: String) async throws -> Int32 {
            defer { cycling = false }
            let escape = dismiss == "Escape"
            if soak {
                guard fixtureIsFocused(), fixtureOwnsBand(), orderedPanel() == nil else {
                    print("The hidden panel or another window covered the fixture before opening.")
                    return 1
                }
            } else {
                if escape { takeFocus() } else { try await startSource() }
            }
            let originPID = escape ? getpid() : source.processIdentifier
            /// Confirms that the designated source still owns foreground activation before opening the panel.
            func sourceIsActive() -> Bool { NSWorkspace.shared.frontmostApplication?.processIdentifier == originPID }
            guard await waitUntil(sourceIsActive, canContinue: canContinue), let icon = trayIcon(), canContinue()
            else { print("Source app did not have focus before \(dismiss)."); return 2 }
            // AXPress can block while the menu is tracking. Wait for the actual item instead.
            AXUIElementSetMessagingTimeout(icon, 0.1)
            AXUIElementPerformAction(icon, "AXPress" as CFString)
            /// Locates the open command after the Accessibility press has started menu tracking.
            func openItem() -> AXUIElement? {
                children(icon).flatMap(children).first {
                    guard let title = attribute($0, "AXTitle") as? String else { return false }
                    return title == "Open panel" || title.hasPrefix("Open panel · ")
                }
            }
            guard await waitUntil({ openItem() != nil }, canContinue: canContinue),
                  let item = openItem(), sourceIsActive(), canContinue()
            else { print("Tray unavailable or source lost focus before opening the panel."); return 2 }
            let openedAt = ProcessInfo.processInfo.systemUptime
            cycling = soak
            guard AXUIElementPerformAction(item, "AXPress" as CFString) == .success,
                  await waitUntil({ orderedPanel() != nil && NSWorkspace.shared.frontmostApplication?.processIdentifier == pid },
                                  canContinue: canContinue)
            else { print("Tray did not activate the panel."); return 2 }

            let point = NSPoint(x: band.midX, y: band.midY)
            guard await waitUntil({ NSWindow.windowNumber(at: point, belowWindowWithWindowNumber: 0) == orderedPanel() },
                                  canContinue: canContinue),
                  let number = orderedPanel()
            else { print("Visible panel missed the test point."); return 2 }
            guard await waitUntil({ attribute(client, "AXFocusedWindow") != nil }, canContinue: canContinue),
                  let window = (attribute(client, "AXWindows") as? [AXUIElement])?.first
            else { print("Visible panel unavailable to Accessibility."); return 2 }
            if escape {
                if soak && (!canContinue() || NSWorkspace.shared.frontmostApplication?.processIdentifier != pid) {
                    print("The expected foreground session was interrupted before Escape.")
                    return 2
                }
                for down in [true, false] {
                    CGEvent(keyboardEventSource: nil, virtualKey: 53, keyDown: down)?.postToPid(pid)
                }
            } else {
                // Exercise both sides of the tray's 600 ms transient dismissal guard.
                if dismiss == "normal switch" { try await Task.sleep(nanoseconds: 750_000_000) }
                takeFocus()
                guard await waitUntil({ fixture.isKeyWindow && app.isActive })
                else { print("Could not activate the third application."); return 2 }
                if dismiss == "fast switch" && ProcessInfo.processInfo.systemUptime - openedAt >= 0.6 {
                    print("The switch missed the tray guard interval.")
                    return 2
                }
            }
            if !(await waitUntil({ orderedPanel() == nil }, seconds: 0.4, canContinue: canContinue)) {
                print("\(dismiss) left the panel ordered in.")
                return 1
            }
            if !(await waitUntil({ fixture.isKeyWindow && app.isActive }, canContinue: canContinue)) {
                print("The other application did not retain focus after \(dismiss).")
                return 1
            }
            if !soak {
                // Model a window manager moving a parked frame back onto the display.
                // A genuinely hidden window can disappear from AXWindows altogether.
                var origin = CGPoint(x: 0, y: display.height - 296)
                let move = AXUIElementSetAttributeValue(window, "AXPosition" as CFString, AXValueCreate(.cgPoint, &origin)!)
                if move != .success && (attribute(client, "AXWindows") as? [AXUIElement])?.isEmpty != true {
                    print("Could not reposition a panel still exposed by Accessibility.")
                    return 2
                }
            }
            try await Task.sleep(nanoseconds: 150_000_000)
            let recipient = NSWindow.windowNumber(at: point, belowWindowWithWindowNumber: 0)
            if recipient == number || orderedPanel() != nil {
                print("Hidden panel intercepts the bottom of the display after \(dismiss).")
                return 1
            }
            guard recipient == fixture.windowNumber, fixtureOwnsBand(), fixture.isKeyWindow && app.isActive else {
                print("The test window lost focus or was covered after \(dismiss).")
                return 2
            }
            return 0
        }

        if soak {
            guard !failed else { return 1 }
            print("72-hour soak started in the confirmed isolated session.")
            return try await runSoak(pid: pid, isRunning: { target.isRunning }, fixtureIsFocused: fixtureIsFocused,
                                     inspectHiddenBand: inspectHiddenBand, interruption: interruption) {
                try await exercise("Escape")
            }
        }
        for dismiss in ["Escape", "fast switch", "normal switch"] {
            let result = try await exercise(dismiss)
            if result != 0 { return result }
        }
        guard target.isRunning else { print("ClipboardPal exited unexpectedly."); return 2 }
        return failed ? 1 : 0
    }

    let result: Int32
    do {
        result = try await checkTarget()
    } catch {
        observing = false
        _ = await cleanup()
        throw error
    }
    observing = false
    let cancelledBeforeCleanup = cancelled.withLock { $0 }
    guard await cleanup() else {
        if soak { print("72-hour soak incomplete. Cleanup failed.") }
        return 2
    }
    if soak && cancelled.withLock({ $0 }) {
        if !cancelledBeforeCleanup || result == 0 { print("72-hour soak incomplete. The soak was cancelled.") }
        return 2
    }
    if result == 0 {
        print(soak ? "72-hour hidden-panel soak passed." : "Background startup, tray reopen, Escape, fast and normal app switches passed.")
    }
    return result
}

Task { @MainActor in
    do { exit(try await run()) } catch { print("Could not run the test."); exit(2) }
}
app.run()
#else
/// Exercises the actual observation loop with synthetic time. No AppKit code is linked into this executable.
struct SoakMonitorTests {
    enum Event: CaseIterable {
        case uninterrupted, covered, lastProbeCovered, unavailable, interrupted, stall, sleep, exited, focusLost, failedCycle
    }

    /// Simulates minute boundaries, a quiet interval and a last-second obstruction without waiting or posting input.
    @MainActor static func check() async throws {
        for event in Event.allCases {
            let start = ContinuousClock.now
            let awakeStart = SuspendingClock.now
            var elapsed = Duration.zero
            var cycles = 0
            var inspected = 0
            let result = try await runSoak(
                pid: getpid(),
                isRunning: { event != .exited || elapsed == .zero },
                fixtureIsFocused: { event != .focusLost || elapsed == .zero },
                inspectHiddenBand: {
                    inspected += 1
                    if event == .covered && elapsed == .seconds(27) { return .obstructed }
                    if event == .lastProbeCovered && elapsed == .seconds(259_200) { return .obstructed }
                    if event == .unavailable && elapsed > .zero { return .unavailable }
                    return .clear(windowCount: 1)
                },
                interruption: { event == .interrupted && cycles == 1 ? "Fixture cancelled." : nil },
                continuous: { start + elapsed },
                awake: { event == .sleep ? awakeStart : awakeStart + elapsed },
                sleepUntil: { deadline in
                    let next = start.duration(to: deadline)
                    precondition(next > elapsed && next - elapsed <= .seconds(1))
                    elapsed = event == .stall && next == .seconds(2) ? .seconds(24) : next
                },
                report: { _ in },
                cycle: {
                    precondition(elapsed == .seconds(60 * cycles))
                    cycles += 1
                    return event == .failedCycle ? 1 : 0
                })
            switch event {
            case .uninterrupted, .lastProbeCovered:
                precondition(result == (event == .uninterrupted ? 0 : 1))
                precondition(cycles == 4_320 && elapsed == .seconds(259_200))
                precondition(inspected == 259_201 + cycles)
            case .covered, .failedCycle:
                precondition(result == 1 && cycles == 1)
            case .unavailable, .interrupted, .stall, .sleep, .exited, .focusLost:
                precondition(result == 2 && cycles == 1)
            }
        }
        print("Passed \(Event.allCases.count) synthetic schedule checks. No desktop session was exercised.")
    }
}

try await SoakMonitorTests.check()
#endif
