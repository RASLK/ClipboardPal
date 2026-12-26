import AppKit
import CoreGraphics
import Darwin

// Run in an idle, unlocked macOS GUI session with ClipboardPal closed.
// swiftc -parse-as-library tests/macos/ScreenshotFocus.swift -o /tmp/clipboardpal-screenshot-focus
// /tmp/clipboardpal-screenshot-focus /absolute/path/to/ClipboardPal.app

@MainActor
private final class FocusLoss {
    var appResigns = 0
    var keyResigns = 0
}

@main
struct ScreenshotFocus {
    private static let bundleID = "com.raslk.clipboardpal"

    /// Validates the application bundle and starts the focus fixture on the AppKit event loop
    @MainActor
    static func main() {
        guard CommandLine.arguments.count == 2,
              let bundle = Bundle(path: CommandLine.arguments[1]),
              bundle.bundleIdentifier == bundleID else {
            print("Usage: ScreenshotFocus /path/to/ClipboardPal.app")
            exit(2)
        }

        let application = NSApplication.shared
        guard application.setActivationPolicy(.regular) else {
            print("Fixture could not become a GUI application.")
            exit(2)
        }
        Task { @MainActor in
            exit(await run(bundle.bundleURL))
        }
        application.run()
    }

    /// Cold-launches the screenshot overlay in an isolated profile and checks that the fixture retains focus
    @MainActor
    private static func run(_ bundleURL: URL) async -> Int32 {
        let workspace = NSWorkspace.shared
        guard !isClipboardPalRunning(workspace) else {
            print("Close the running ClipboardPal instance before testing.")
            return 2
        }

        let fixture = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 360, height: 220),
                               styleMask: [.titled], backing: .buffered, defer: false)
        fixture.title = "ClipboardPal screenshot focus fixture"
        fixture.center()
        fixture.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        defer { fixture.orderOut(nil) }

        let ownPID = ProcessInfo.processInfo.processIdentifier
        // Require AppKit activation, key-window status, and foreground process to agree
        func fixtureHasFocus() -> Bool {
            NSApp.isActive && fixture.isKeyWindow && workspace.frontmostApplication?.processIdentifier == ownPID
        }
        guard await wait(seconds: 3, for: { fixtureHasFocus() }) else {
            print("Fixture could not obtain foreground and key-window focus.")
            return 2
        }

        let files = FileManager.default
        let profile = files.temporaryDirectory.appendingPathComponent("clipboardpal-focus-\(UUID().uuidString)")
        var target: NSRunningApplication?
        defer {
            if target?.isTerminated != false {
                try? files.removeItem(at: profile)
            }
        }
        do {
            try files.createDirectory(at: profile, withIntermediateDirectories: false,
                                      attributes: [.posixPermissions: 0o700])
            let settings = #"{"clipboardMonitoringEnabled":false,"permissionClipboardRead":false}"#
            try Data(settings.utf8).write(to: profile.appendingPathComponent("settings.json"), options: .atomic)
        } catch {
            print("Could not create the isolated ClipboardPal profile.")
            return 2
        }

        let loss = FocusLoss()
        let notifications = NotificationCenter.default
        let appObserver = notifications.addObserver(forName: NSApplication.didResignActiveNotification,
                                                     object: NSApp, queue: .main) { _ in
            MainActor.assumeIsolated { loss.appResigns += 1 }
        }
        let windowObserver = notifications.addObserver(forName: NSWindow.didResignKeyNotification,
                                                        object: fixture, queue: .main) { _ in
            MainActor.assumeIsolated { loss.keyResigns += 1 }
        }
        defer {
            notifications.removeObserver(appObserver)
            notifications.removeObserver(windowObserver)
        }

        guard fixtureHasFocus(), !isClipboardPalRunning(workspace) else {
            print("Fixture focus or ClipboardPal cold-start precondition changed.")
            return 2
        }
        let launch = NSWorkspace.OpenConfiguration()
        launch.activates = false
        launch.addsToRecentItems = false
        launch.createsNewApplicationInstance = true
        launch.arguments = ["--screenshot"]
        launch.environment = ["CLIPBOARDPAL_DATA_DIR": profile.path, "TMPDIR": profile.path, "HOME": profile.path]
        let clipboardPal: NSRunningApplication
        do {
            clipboardPal = try await workspace.openApplication(at: bundleURL, configuration: launch)
            target = clipboardPal
        } catch {
            print("LaunchServices could not launch ClipboardPal.")
            return 2
        }

        let ownerPID = clipboardPal.processIdentifier
        _ = await wait(seconds: 8, for: { clipboardPal.isTerminated || overlayIsVisible(ownerPID: ownerPID) })
        // Give startup notifications already in flight a chance to reach the fixture.
        try? await Task.sleep(nanoseconds: 350_000_000)
        let overlay = !clipboardPal.isTerminated && overlayIsVisible(ownerPID: ownerPID)
        let profileUsed = files.fileExists(atPath: profile.appendingPathComponent("images").path)
        let focused = fixtureHasFocus()
        let appResigns = loss.appResigns
        let keyResigns = loss.keyResigns
        print("overlay=\(overlay) appResigns=\(appResigns) keyResigns=\(keyResigns) fixtureFocused=\(focused)")

        guard !clipboardPal.isTerminated else {
            print("ClipboardPal exited before the quit request.")
            return 2
        }
        guard clipboardPal.terminate(), await wait(seconds: 5, for: { clipboardPal.isTerminated }) else {
            print("ClipboardPal did not finish its normal quit. The isolated profile was retained.")
            return 2
        }
        guard profileUsed else {
            print("ClipboardPal did not initialize the isolated profile.")
            return 2
        }
        print("ClipboardPal quit normally.")
        return overlay && focused && appResigns == 0 && keyResigns == 0 ? 0 : 1
    }

    /// Finds running ClipboardPal copies by bundle identifier or executable name before attempting a cold launch
    private static func isClipboardPalRunning(_ workspace: NSWorkspace) -> Bool {
        workspace.runningApplications.contains { application in
            application.bundleIdentifier == bundleID || application.executableURL?.lastPathComponent == "ClipboardPal"
        }
    }

    /// Locates an overlay-sized on-screen window on an active display using only WindowServer metadata
    private static func overlayIsVisible(ownerPID: pid_t) -> Bool {
        guard let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements],
                                                       kCGNullWindowID) as? [[String: Any]] else { return false }
        return windows.contains { window in
            guard window[kCGWindowOwnerPID as String] as? pid_t == ownerPID,
                  let layer = window[kCGWindowLayer as String] as? Int, layer > 0,
                  let rawBounds = window[kCGWindowBounds as String] as? [String: Any],
                  let bounds = CGRect(dictionaryRepresentation: rawBounds as CFDictionary) else { return false }
            return NSScreen.screens.contains { screen in
                guard let display = screen.deviceDescription[NSDeviceDescriptionKey("NSScreenNumber")] as? NSNumber else {
                    return false
                }
                let displayBounds = CGDisplayBounds(display.uint32Value)
                let coverage = bounds.intersection(displayBounds)
                return coverage.width >= displayBounds.width * 0.65 && coverage.height >= displayBounds.height * 0.65
            }
        }
    }

    /// Polls the condition against system uptime while allowing AppKit events to run
    @MainActor
    private static func wait(seconds: TimeInterval, for condition: () -> Bool) async -> Bool {
        let deadline = ProcessInfo.processInfo.systemUptime + seconds
        while !condition() {
            if ProcessInfo.processInfo.systemUptime >= deadline { return false }
            try? await Task.sleep(nanoseconds: 20_000_000)
        }
        return true
    }
}
