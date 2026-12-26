import AppKit
import CoreGraphics

// Run in an idle, unlocked session with Accessibility permission for the test runner.
// Compile with swiftc so this executable can also act as the second test application.
// See docs/QUALITY.ru.md for the commands.
// Only the isolated child receives AX actions and Escape. No global clicks or screen capture.
guard CommandLine.arguments.count == 2, CommandLine.arguments[0].hasSuffix(".swift") == false else {
    print("Compile HiddenPanel.swift with swiftc and pass the path to the ClipboardPal executable.")
    exit(2)
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let display = CGDisplayBounds(CGMainDisplayID())
let fixture = NSWindow(contentRect: NSRect(x: display.midX - 160, y: 60, width: 320, height: 190),
                       styleMask: [.titled], backing: .buffered, defer: false)
fixture.title = "ClipboardPal focus test"

/// Activates the test app and makes its fixture window the keyboard target
@MainActor func takeFocus() {
    fixture.makeKeyAndOrderFront(nil)
    app.activate(ignoringOtherApps: true)
}

// An independent source app lets the test switch to a *different* app after opening.
if CommandLine.arguments[1] == "--source-window" {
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

/// Polls the condition on the main actor until it succeeds or the deadline passes
@MainActor func waitUntil(_ condition: () -> Bool, seconds: TimeInterval = 4) async -> Bool {
    let deadline = Date().addingTimeInterval(seconds)
    while !condition() {
        if Date() >= deadline { return false }
        try? await Task.sleep(nanoseconds: 50_000_000)
    }
    return true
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

/// Launches an isolated ClipboardPal child and checks background startup, tray reopen, and panel dismissal
@MainActor func run() async throws -> Int32 {
    takeFocus()
    guard await waitUntil({ fixture.isKeyWindow && app.isActive }) else {
        print("The focus test needs an idle, unlocked desktop.")
        return 2
    }
    let files = FileManager.default
    let profile = files.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try files.createDirectory(at: profile, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
    var source = Process()
    let runner = URL(fileURLWithPath: CommandLine.arguments[0])
    // Starts a separate instance of the fixture so switching away from the panel can be observed
    func startSource() throws {
        if source.isRunning { source.terminate() }
        source = Process()
        source.executableURL = runner
        source.arguments = ["--source-window"]
        try source.run()
    }
    let target = Process()
    // Stops the child processes and deletes the isolated profile only after ClipboardPal exits
    func cleanup() {
        if source.isRunning { source.terminate() }
        if target.isRunning { target.terminate() }
        let deadline = Date().addingTimeInterval(2)
        while target.isRunning && Date() < deadline { Thread.sleep(forTimeInterval: 0.02) }
        if !target.isRunning { try? files.removeItem(at: profile) }
        fixture.orderOut(nil)
    }
    defer { cleanup() }
    let settings = """
    {"SchemaVersion":3,"ClipboardMonitoringEnabled":false,"PermissionClipboardRead":false,
     "ShowTrayIcon":true,"HidePopupOnOutsideClick":true,"KeepWindowOnTop":true,
     "PanelHeight":296,"PanelDock":"bottom","OpenAtPointer":false,"HotEdgeEnabled":false}
    """
    try Data(settings.utf8).write(to: profile.appendingPathComponent("settings.json"))
    target.executableURL = URL(fileURLWithPath: CommandLine.arguments[1])
    var environment = ProcessInfo.processInfo.environment
    environment["CLIPBOARDPAL_DATA_DIR"] = profile.path
    environment["HOME"] = profile.path
    target.environment = environment
    try target.run()
    let pid = target.processIdentifier
    let client = AXUIElementCreateApplication(pid)
    AXUIElementSetMessagingTimeout(client, 0.4)

    // Test WindowServer's visibility flag separately from the panel's position. A
    // frame outside the screen can still be marked on-screen on the current Space.
    // Finds the isolated child's on-screen panel by its window dimensions
    func orderedPanel() -> Int? {
        let windows = CGWindowListCopyWindowInfo([.optionAll, .excludeDesktopElements],
                                                 kCGNullWindowID) as? [[String: Any]] ?? []
        for window in windows where window[kCGWindowOwnerPID as String] as? Int32 == pid {
            if window[kCGWindowIsOnscreen as String] as? Bool == true,
               let bounds = window[kCGWindowBounds as String] as? [String: CGFloat],
               bounds["Height"] == 296, (bounds["Width"] ?? 0) > 250 {
                return window[kCGWindowNumber as String] as? Int
            }
        }
        return nil
    }

    // Uses the child's Accessibility menu-bar extras to locate its tray icon
    func trayIcon() -> AXUIElement? {
        guard let menuBar = attribute(client, "AXExtrasMenuBar"),
              CFGetTypeID(menuBar) == AXUIElementGetTypeID() else { return nil }
        return children(menuBar as! AXUIElement).first
    }

    guard await waitUntil({ trayIcon() != nil }) else { print("Tray unavailable."); return 2 }
    try await Task.sleep(nanoseconds: 500_000_000)
    var failed = false
    if NSWorkspace.shared.frontmostApplication?.processIdentifier == pid {
        print("Background launch took foreground activation.")
        failed = true
    }
    if orderedPanel() != nil {
        print("Background launch left the panel ordered in.")
        failed = true
    }
    for dismiss in ["Escape", "fast switch", "normal switch"] {
        let escape = dismiss == "Escape"
        if escape { takeFocus() } else { try startSource() }
        let originPID = escape ? getpid() : source.processIdentifier
        // Confirm that the designated source still owns foreground activation before opening the panel
        func sourceIsActive() -> Bool { NSWorkspace.shared.frontmostApplication?.processIdentifier == originPID }
        guard await waitUntil(sourceIsActive), let icon = trayIcon()
        else { print("Source app did not have focus before \(dismiss)."); return 2 }
        // AXPress can block while the menu is tracking. Wait for the actual item instead.
        AXUIElementSetMessagingTimeout(icon, 0.1)
        AXUIElementPerformAction(icon, "AXPress" as CFString)
        // Locate the open command after the Accessibility press has started menu tracking
        func openItem() -> AXUIElement? {
            children(icon).flatMap(children).first { attribute($0, "AXTitle") as? String == "Open panel" }
        }
        guard await waitUntil({ openItem() != nil }), let item = openItem(), sourceIsActive()
        else { print("Tray unavailable or source lost focus before opening the panel."); return 2 }
        let openedAt = ProcessInfo.processInfo.systemUptime
        guard AXUIElementPerformAction(item, "AXPress" as CFString) == .success,
              await waitUntil({ orderedPanel() != nil && NSWorkspace.shared.frontmostApplication?.processIdentifier == pid })
        else { print("Tray did not activate the panel."); return 2 }

        let point = NSPoint(x: display.midX, y: 150)
        guard await waitUntil({ NSWindow.windowNumber(at: point, belowWindowWithWindowNumber: 0) == orderedPanel() }),
              let number = orderedPanel()
        else { print("Visible panel missed the test point."); return 2 }
        guard await waitUntil({ attribute(client, "AXFocusedWindow") != nil }),
              let window = (attribute(client, "AXWindows") as? [AXUIElement])?.first
        else { print("Visible panel unavailable to Accessibility."); return 2 }
        if escape {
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
        if !(await waitUntil({ orderedPanel() == nil }, seconds: 0.4)) {
            print("\(dismiss) left the panel ordered in.")
            return 1
        }
        if !(await waitUntil({ fixture.isKeyWindow && app.isActive })) {
            print("The other application did not retain focus after \(dismiss).")
            return 1
        }
        // Model a window manager moving a parked frame back onto the display.
        // A genuinely hidden window can disappear from AXWindows altogether.
        var origin = CGPoint(x: 0, y: display.height - 296)
        let move = AXUIElementSetAttributeValue(window, "AXPosition" as CFString, AXValueCreate(.cgPoint, &origin)!)
        if move != .success && (attribute(client, "AXWindows") as? [AXUIElement])?.isEmpty != true {
            print("Could not reposition a panel still exposed by Accessibility.")
            return 2
        }
        try await Task.sleep(nanoseconds: 150_000_000)
        let recipient = NSWindow.windowNumber(at: point, belowWindowWithWindowNumber: 0)
        if recipient == number || orderedPanel() != nil {
            print("Hidden panel intercepts the bottom of the display after \(dismiss).")
            return 1
        }
        guard recipient == fixture.windowNumber, fixture.isKeyWindow && app.isActive else {
            print("The test window lost focus or was covered after \(dismiss).")
            return 2
        }
    }
    guard target.isRunning else { print("ClipboardPal exited unexpectedly."); return 2 }
    if !failed { print("Background startup, tray reopen, Escape, fast and normal app switches passed.") }
    return failed ? 1 : 0
}

Task { @MainActor in
    do { exit(try await run()) } catch { print("Could not run the test."); exit(2) }
}
app.run()
