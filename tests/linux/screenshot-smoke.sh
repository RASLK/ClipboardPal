#!/usr/bin/env bash
# Requires xvfb-run, Openbox, xdotool, xclip, scrot, GTK 3 Python bindings and DejaVu Sans.
# Keep the X server private and start ClipboardPal before any clipboard client creates atoms.
set -euo pipefail
binary=$(realpath "${1:?Pass the Linux ClipboardPal executable}")
toolbar="$(dirname "$0")/screenshot-toolbar.json"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT

env -u DISPLAY -u WAYLAND_DISPLAY XDG_SESSION_TYPE=x11 GDK_BACKEND=x11 NO_AT_BRIDGE=1 \
    HOME="$work" CLIPBOARDPAL_DATA_DIR="$work/profile" DOTNET_BUNDLE_EXTRACT_BASE_DIR="$work/extract" \
    timeout -k 3 65 xvfb-run -a -s '-screen 0 1280x800x24 -nolisten tcp +extension XTEST' \
    python3 - "$binary" "$toolbar" <<'PY'
import json
import os
from pathlib import Path
import signal
import struct
import subprocess
import sys
import time
import gi

gi.require_version("GdkPixbuf", "2.0")
from gi.repository import GdkPixbuf

toolbar = json.loads(Path(sys.argv[2]).read_text())
profile = Path(os.environ["CLIPBOARDPAL_DATA_DIR"])
profile.mkdir()
(profile / "settings.json").write_text(json.dumps({
    "SchemaVersion": 3, "ShowTrayIcon": False, "ClipboardMonitoringEnabled": True,
    "ScreenshotHotkeyEnabled": True, "ScreenshotEscSavesOcrText": True,
    "ScreenshotHotkey": {"Win": False, "Ctrl": True, "Shift": True, "KeyName": "F7"}
}))

def wait(check, reason, seconds=10):
    """Poll the fixture until its state is observable or the deadline expires."""
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        value = check()
        if value:
            return value
        time.sleep(0.03)
    raise RuntimeError(reason)

def x(*args):
    """Send input or query geometry only on the private X server."""
    return subprocess.run(["xdotool", *args], capture_output=True, timeout=3).stdout

def overlay():
    """Identify the full-screen selection host by name and dimensions."""
    for window in x("search", "--onlyvisible", "--name", "^ClipboardPal$").split():
        bounds = x("getwindowgeometry", "--shell", window)
        if b"WIDTH=1280" in bounds and b"HEIGHT=800" in bounds:
            return True
    return False

def select():
    """Drag the same 860 by 245 region as the headless toolbar test."""
    wait(overlay, "Screenshot hotkey did not open the overlay")
    time.sleep(0.4)
    x("mousemove", "170", "145", "mousedown", "1", "sleep", "0.15",
      "mousemove", "1030", "390", "sleep", "0.15", "mouseup", "1")
    time.sleep(0.25)

def toolbar_click(name):
    """Use centers checked by LinuxSmokeClicksReachTheirNamedCommands at 1280 by 800 and 1x."""
    column, row = toolbar[name]
    # Keep consecutive clicks on adjacent tools distinct from a double click.
    x("mousemove", str(column), str(row), "sleep", "0.12", "click", "1", "sleep", "0.32")

def screenshot_hotkey():
    # Give the native hook separate key-down/keyup events even on an emulated desktop.
    x("key", "--clearmodifiers", "--delay", "70", "ctrl+shift+F7")

def clip(target):
    """Request one selection target from the private X11 clipboard."""
    return subprocess.run(["xclip", "-out", "-selection", "clipboard", "-target", target],
                          capture_output=True, timeout=3).stdout

def worker():
    # Only inspect children of this fixture's process. Pause a real inference before it can finish.
    for children in Path("/proc", str(app.pid), "task").glob("*/children"):
        try:
            for pid in children.read_text().split():
                if b"--onnx-worker" in Path("/proc", pid, "cmdline").read_bytes().split(b"\0"):
                    os.kill(int(pid), signal.SIGSTOP)
                    return int(pid)
        except (FileNotFoundError, ProcessLookupError):
            continue

def indexed():
    """Wait for both the screenshot search index and the separate OCR card."""
    path = profile / "history.json"
    if not path.exists():
        return False
    items = json.loads(path.read_text())
    return (any("12345" in (i.get("OcrText") or "") for i in items)
            and any("12345" in (i.get("Text") or "") for i in items))

children = []
def launch(*args):
    """Track every fixture process so failure paths can reap it."""
    process = subprocess.Popen(args, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    children.append(process)
    return process

stopped = None
try:
    launch("openbox", "--sm-disable")
    wait(lambda: b"window id" in subprocess.check_output(["xprop", "-root", "_NET_SUPPORTING_WM_CHECK"]),
         "Openbox did not start")
    launch("python3", "-c", """
import gi
gi.require_version("Gtk", "3.0")
from gi.repository import Gtk
window = Gtk.Window(title="OCR fixture")
window.set_decorated(False)
window.move(220, 200)
window.set_default_size(780, 130)
label = Gtk.Label()
label.set_markup('<span font="DejaVu Sans 36">ClipboardPal 12345</span>')
window.add(label)
window.show_all()
Gtk.main()
""")
    wait(lambda: x("search", "--onlyvisible", "--name", "OCR fixture"), "GTK fixture failed")
    app = launch(sys.argv[1], "--screenshot")
    select()
    # A second terminal must not acquire another writer for this same profile.
    duplicate = subprocess.run([sys.argv[1]], start_new_session=True, timeout=5,
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    assert duplicate.returncode == 0 and app.poll() is None
    toolbar_click("TextGoal")
    toolbar_click("CopyTextButton")
    stopped = wait(worker, "Could not pause the native OCR worker")
    wait(lambda: "T (stopped)" in Path("/proc", str(stopped), "status").read_text(),
         "Worker did not enter the stopped state", 3)
    screenshot_hotkey()
    wait(overlay, "A hung OCR worker blocked the next screenshot", 5)
    wait(lambda: not Path("/proc", str(stopped)).exists(), "Cancelled OCR worker survived", 2)
    stopped = None
    select()
    x("key", "Escape")
    wait(indexed, "Esc did not archive the screenshot and its text", 20)
    assert b"image/png" in clip("TARGETS").splitlines()
    assert struct.unpack(">II", clip("image/png")[16:24]) == (860, 245)
    screenshot_hotkey()
    select()
    toolbar_click("TextGoal")
    toolbar_click("CopyTextButton")
    wait(lambda: b"12345" in clip("UTF8_STRING"), "OCR text did not reach another X11 client", 20)

    screenshot_hotkey()
    select()
    toolbar_click("MarkupGoal")
    toolbar_click("RedactButton")
    x("mousemove", "435", "210", "mousedown", "1", "sleep", "0.12",
      "mousemove", "530", "235", "sleep", "0.12", "mouseup", "1")
    toolbar_click("EditMarkButton")
    x("mousemove", "480", "222", "mousedown", "1", "sleep", "0.12",
      "mousemove", "534", "232", "sleep", "0.12", "mouseup", "1")
    # Initialize the independent pixel reader only after the clean-server clipboard and OCR checks.
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk
    Gdk.init([])
    root = Gdk.get_default_root_window()

    def marker_visible():
        """Check the red ring in the private Xvfb framebuffer before issuing the next keyboard command."""
        dot = Gdk.pixbuf_get_from_window(root, 571, 228, 1, 1)
        red, green, blue = dot.get_pixels()[:3]
        return red > 230 and green < 120 and blue < 115

    toolbar_click("NumberButton")
    x("mousemove", "560", "228", "sleep", "0.12", "click", "1")
    wait(marker_visible, "The numbered marker was not drawn", 3)
    x("key", "--delay", "85", "ctrl+z")
    wait(lambda: not marker_visible(), "Undo did not remove the marker", 3)
    x("key", "--delay", "85", "ctrl+y")
    wait(marker_visible, "Redo did not redraw the marker", 3)
    toolbar_click("CopyButton")
    png = wait(lambda: clip("image/png"), "The annotated PNG did not reach another X11 client", 10)
    assert struct.unpack(">II", png[16:24]) == (860, 245)
    loader = GdkPixbuf.PixbufLoader.new_with_type("png")
    loader.write(png)
    loader.close()
    pixels = loader.get_pixbuf()

    def pixel(x_pos, y_pos):
        """Read an RGB pixel by translating desktop coordinates into the cropped PNG."""
        offset = (y_pos - 145) * pixels.get_rowstride() + (x_pos - 170) * pixels.get_n_channels()
        return tuple(pixels.get_pixels()[offset:offset + 3])

    assert pixel(534, 232) == (0, 0, 0), "The moved cover did not render as opaque black"
    red, green, blue = pixel(571, 228)
    assert red > 230 and green < 120 and blue < 115, "Redo did not restore the numbered marker"
    assert not (profile / "crash.log").exists()
    print("Interrupted OCR, Esc archival, moved opaque cover, keyboard redo, PNG and text passed on a fresh X server.")
finally:
    if stopped and Path("/proc", str(stopped)).exists():
        os.kill(stopped, signal.SIGKILL)
    for process in reversed(children):
        process.terminate()
        try:
            process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
PY
