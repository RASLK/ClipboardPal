import ctypes as c
from os import kill
from pathlib import Path
from signal import SIGCONT
import sys
from time import monotonic, sleep


class KeyEvent(c.Structure):
    _fields_ = [
        ("type", c.c_int), ("serial", c.c_ulong), ("send_event", c.c_int),
        ("display", c.c_void_p), ("window", c.c_ulong), ("root", c.c_ulong),
        ("subwindow", c.c_ulong), ("time", c.c_ulong),
        ("x", c.c_int), ("y", c.c_int), ("x_root", c.c_int), ("y_root", c.c_int),
        ("state", c.c_uint), ("keycode", c.c_uint), ("same_screen", c.c_int),
    ]


class ClientMessage(c.Structure):
    _fields_ = [
        ("type", c.c_int), ("serial", c.c_ulong), ("send_event", c.c_int),
        ("display", c.c_void_p), ("window", c.c_ulong), ("message_type", c.c_ulong),
        ("format", c.c_int), ("data", c.c_long * 5),
    ]


class Event(c.Union):
    _fields_ = [("key", KeyEvent), ("message", ClientMessage), ("padding", c.c_long * 24)]


work = Path(sys.argv[1])
target = int(sys.argv[2])
other = int(sys.argv[3])
window_manager = int(sys.argv[4])
replacement = sys.argv[5]
x11 = c.CDLL("libX11.so.6")
x11.XOpenDisplay.argtypes = [c.c_char_p]
x11.XOpenDisplay.restype = c.c_void_p
x11.XCloseDisplay.argtypes = [c.c_void_p]
x11.XDefaultRootWindow.argtypes = [c.c_void_p]
x11.XDefaultRootWindow.restype = c.c_ulong
x11.XInternAtom.argtypes = [c.c_void_p, c.c_char_p, c.c_int]
x11.XInternAtom.restype = c.c_ulong
x11.XGetSelectionOwner.argtypes = [c.c_void_p, c.c_ulong]
x11.XGetSelectionOwner.restype = c.c_ulong
x11.XGrabKeyboard.argtypes = [c.c_void_p, c.c_ulong, c.c_int, c.c_int, c.c_int, c.c_ulong]
x11.XSelectInput.argtypes = [c.c_void_p, c.c_ulong, c.c_long]
x11.XKeysymToKeycode.argtypes = [c.c_void_p, c.c_ulong]
x11.XKeysymToKeycode.restype = c.c_ubyte
x11.XPending.argtypes = [c.c_void_p]
x11.XNextEvent.argtypes = [c.c_void_p, c.POINTER(Event)]

display = x11.XOpenDisplay(None)
if not display:
    raise SystemExit("Could not connect to test display")

try:
    paste_key = x11.XKeysymToKeycode(display, ord("v"))
    active_window = x11.XInternAtom(display, b"_NET_ACTIVE_WINDOW", 1)
    clipboard = x11.XInternAtom(display, b"CLIPBOARD", 0)
    x11.XSelectInput(display, x11.XDefaultRootWindow(display), 1 << 19)  # SubstructureNotifyMask
    x11.XSelectInput(display, other, 3)  # KeyPressMask | KeyReleaseMask
    x11.XPending(display)  # Flush the event subscriptions.
    (work / "race-observer-ready").touch()

    while not (work / "observer-stop").exists():
        while x11.XPending(display):
            event = Event()
            x11.XNextEvent(display, c.byref(event))
            if event.key.type == 2 and event.key.state & 4 and event.key.keycode == paste_key:
                (work / "unexpected-paste-key").touch()
            if (event.message.type != 33 or event.message.message_type != active_window
                    or event.message.window != target or event.message.data[0] != 1):
                continue

            arm = work / "armed-race"
            if not arm.exists():
                continue
            action = arm.read_text()
            arm.unlink()
            # ClipboardPal sends this focus request after its clipboard write and ownership check.
            # Openbox is paused until this client changes the clipboard or grabs the keyboard.
            try:
                if action == "overwrite":
                    previous_owner = x11.XGetSelectionOwner(display, clipboard)
                    (work / "replacement").write_text(replacement)
                    (work / "replacement").replace(work / "copy")
                    deadline = monotonic() + .15
                    while monotonic() < deadline:
                        owner = x11.XGetSelectionOwner(display, clipboard)
                        if owner and owner != previous_owner:
                            break
                        sleep(.002)
                    else:
                        raise SystemExit("The X server did not acknowledge a new clipboard owner")
                elif action == "grab":
                    if x11.XGrabKeyboard(display, other, 0, 1, 1, 0) != 0:
                        raise SystemExit("Could not grab the test keyboard")
                else:
                    raise SystemExit("Unknown test action")
            finally:
                kill(window_manager, SIGCONT)
            (work / f"{action}-ready").touch()
        sleep(.005)
finally:
    x11.XCloseDisplay(display)
