from pathlib import Path
import sys

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import Gdk, GLib, Gtk


directory = Path(sys.argv[1])
windows = {}
for name in ("A", "B"):
    window = Gtk.Window(title=f"ClipboardPal test field {name}")
    window.set_default_size(360, 60)
    entry = Gtk.Entry()
    result = directory / f"field-{name}"
    entry.connect("changed", lambda field, result=result: result.write_text(field.get_text()))
    window.add(entry)
    window.show_all()
    entry.grab_focus()
    windows[name] = window

clipboard = Gtk.Clipboard.get(Gdk.SELECTION_CLIPBOARD)


def update_fixture():
    """Apply copy and close requests on the GTK thread while keeping the other field available."""
    copy = directory / "copy"
    if copy.exists():
        clipboard.set_text(copy.read_text(), -1)
        copy.unlink()

    close = directory / "close-A"
    if close.exists():
        windows.pop("A").destroy()
        close.unlink()

    return True


GLib.timeout_add(10, update_fixture)
Gtk.main()
