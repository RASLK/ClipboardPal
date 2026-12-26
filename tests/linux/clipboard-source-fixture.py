import ctypes
import json
from pathlib import Path
import sys

# Owner queries and JSON checks must not initialize GTK or open a second display connection.
if __name__ == "__main__" and sys.argv[1:2] == ["serve"]:
    import gi

    gi.require_version("Gtk", "3.0")
    from gi.repository import Gdk, GLib, Gtk


def run_source(directory, name):
    """Run a named GTK writer so the application can distinguish allowed and excluded processes."""
    set_process_name = 15  # PR_SET_NAME is also reflected in /proc/<pid>/comm.
    if ctypes.CDLL(None).prctl(set_process_name, ctypes.c_char_p(name.encode()), 0, 0, 0) != 0:
        raise RuntimeError("Could not set the fixture process name")

    window = Gtk.Window(title=f"ClipboardPal synthetic source {name}")
    window.set_default_size(360, 60)
    window.add(Gtk.Entry())
    window.show_all()

    clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)
    trigger = directory / f"copy-{name}"
    receipt = directory / f"done-{name}"

    def copy_requested_text():
        """Acknowledge a synthetic copy only after the X server has processed the ownership change."""
        if trigger.exists():
            clipboard.set_text(trigger.read_text(), -1)
            Gdk.Display.get_default().sync()
            trigger.unlink()
            receipt.touch()
        return True

    GLib.timeout_add(15, copy_requested_text)
    Gtk.main()


def read_x11_owner(initialize_atoms):
    """Prepare selection atoms or report the current owner on the private display."""
    xlib = ctypes.CDLL("libX11.so.6")
    xlib.XOpenDisplay.argtypes = [ctypes.c_char_p]
    xlib.XOpenDisplay.restype = ctypes.c_void_p
    xlib.XCloseDisplay.argtypes = [ctypes.c_void_p]
    xlib.XInternAtom.argtypes = [ctypes.c_void_p, ctypes.c_char_p, ctypes.c_int]
    xlib.XInternAtom.restype = ctypes.c_ulong
    xlib.XGetSelectionOwner.argtypes = [ctypes.c_void_p, ctypes.c_ulong]
    xlib.XGetSelectionOwner.restype = ctypes.c_ulong
    display = xlib.XOpenDisplay(None)
    if not display:
        raise RuntimeError("Could not connect to the private X server")
    try:
        if initialize_atoms:
            for name in (b"TARGETS", b"CLIPBOARD", b"UTF8_STRING", b"TIMESTAMP"):
                if not xlib.XInternAtom(display, name, 0):
                    raise RuntimeError("Could not initialize the fixture clipboard atoms")
        else:
            clipboard = xlib.XInternAtom(display, b"CLIPBOARD", 0)
            print(xlib.XGetSelectionOwner(display, clipboard))
    finally:
        xlib.XCloseDisplay(display)


def count_history(path, text, source):
    """Count exact fixture entries with an optional case-insensitive source filter."""
    records = json.loads(path.read_text())
    print(sum(
        row.get("Text") == text
        and (not source or (row.get("SourceApp") or "").lower() == source)
        for row in records
    ))


if __name__ == "__main__":
    command = sys.argv[1]
    if command == "serve":
        run_source(Path(sys.argv[2]), sys.argv[3])
    elif command in ("owner", "init-atoms"):
        read_x11_owner(command == "init-atoms")
    elif command == "count":
        count_history(Path(sys.argv[2]), sys.argv[3], sys.argv[4])
    else:
        raise SystemExit(f"Unknown fixture command {command}")
