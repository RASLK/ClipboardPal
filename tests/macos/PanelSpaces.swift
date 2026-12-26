import AppKit
import CoreGraphics

// Run in an unlocked GUI session: swift tests/macos/PanelSpaces.swift /path/to/ClipboardPal
// The fixture creates its own fullscreen Space and checks only window metadata.
guard CommandLine.arguments.count == 2 else { exit(2) }
let app = NSApplication.shared
app.setActivationPolicy(.regular)
let fixture = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 500, height: 300),
                       styleMask: [.titled, .resizable], backing: .buffered, defer: false)
fixture.title = "ClipboardPal Space test"
fixture.collectionBehavior = .fullScreenPrimary
fixture.center()
fixture.makeKeyAndOrderFront(nil)
app.activate(ignoringOtherApps: true)

let profile = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
try FileManager.default.createDirectory(at: profile, withIntermediateDirectories: false,
                                        attributes: [.posixPermissions: 0o700])
let settings = """
{"SchemaVersion":3,"ClipboardMonitoringEnabled":false,"PermissionClipboardRead":false,
 "ShowTrayIcon":false,"HidePopupOnOutsideClick":false,"KeepWindowOnTop":true,
 "PanelHeight":296,"PanelDock":"bottom","OpenAtPointer":false}
"""
try Data(settings.utf8).write(to: profile.appendingPathComponent("settings.json"))
let target = Process()
target.executableURL = URL(fileURLWithPath: CommandLine.arguments[1])
target.arguments = ["--show-panel"]
var environment = ProcessInfo.processInfo.environment
environment["CLIPBOARDPAL_DATA_DIR"] = profile.path
environment["HOME"] = profile.path
target.environment = environment
try target.run()

/// Checks whether the child owns an on-screen window with the panel's expected display coverage
func panelOnCurrentSpace() -> Bool {
    let display = CGDisplayBounds(CGMainDisplayID())
    let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                             kCGNullWindowID) as? [[String: Any]] ?? []
    return windows.contains { window in
        guard window[kCGWindowOwnerPID as String] as? Int32 == target.processIdentifier,
              let bounds = window[kCGWindowBounds as String] as? [String: CGFloat],
              let x = bounds["X"], let y = bounds["Y"],
              let width = bounds["Width"], let height = bounds["Height"] else { return false }
        let visible = display.intersection(CGRect(x: x, y: y, width: width, height: height))
        return visible.width >= display.width * 0.8 && visible.height >= 250
    }
}

/// Reports the fixture result, stops the child, and removes its profile after exit
@MainActor func finish(_ code: Int32, _ message: String) -> Never {
    print(message)
    if target.isRunning { target.terminate() }
    fixture.orderOut(nil)
    let deadline = Date().addingTimeInterval(2)
    while target.isRunning && Date() < deadline {
        RunLoop.current.run(until: Date().addingTimeInterval(0.05))
    }
    if !target.isRunning { try? FileManager.default.removeItem(at: profile) }
    exit(code)
}

let observer = NotificationCenter.default.addObserver(forName: NSWindow.didEnterFullScreenNotification,
                                                       object: fixture, queue: .main) { _ in
    DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) {
        guard fixture.isKeyWindow, target.isRunning else { finish(2, "Fixture lost focus or client exited.") }
        if panelOnCurrentSpace() { finish(0, "Panel visible on both Spaces.") }
        finish(1, "Panel was left behind on the original Space.")
    }
}
Timer.scheduledTimer(withTimeInterval: 0.1, repeats: true) { timer in
    guard panelOnCurrentSpace() else { return }
    timer.invalidate()
    app.activate(ignoringOtherApps: true)
    fixture.makeKeyAndOrderFront(nil)
    fixture.toggleFullScreen(nil)
}
DispatchQueue.main.asyncAfter(deadline: .now() + 15) { finish(2, "Desktop or fullscreen window did not appear.") }
app.run()
