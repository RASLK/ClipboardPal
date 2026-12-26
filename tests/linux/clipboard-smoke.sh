#!/usr/bin/env bash
# Run a Linux Release executable in a private X11 session. Requires Xvfb, xauth,
# Openbox, xdotool, xclip, x11-utils, Python 3 and the GTK 3 GObject bindings.
set -euo pipefail

if [[ $# != 1 || ! -x $1 ]]; then
    printf 'Usage: bash tests/linux/clipboard-smoke.sh /path/to/ClipboardPal\n' >&2
    exit 2
fi

binary=$(realpath "$1")
fixture=$(realpath "$(dirname "$0")/clipboard-fixture.py")
grab_fixture=$(realpath "$(dirname "$0")/keyboard-grab.py")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT

timeout -k 3 80 xvfb-run -a -s '-screen 0 1280x800x24 -nolisten tcp +extension XTEST' \
    bash -s -- "$binary" "$fixture" "$grab_fixture" "$work" <<'SMOKE'
set -euo pipefail

binary=$1
fixture=$2
grab_fixture=$3
work=$4
export CLIPBOARDPAL_DATA_DIR="$work/profile"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$work/extract"
export TMPDIR="$work/tmp"
mkdir -p "$TMPDIR"
export XDG_SESSION_TYPE=x11 GDK_BACKEND=x11 NO_AT_BRIDGE=1
unset WAYLAND_DISPLAY

children=()
# Resume the test window manager before terminating fixture processes.
cleanup() {
    if [[ -n ${wm_pid:-} ]]; then kill -CONT "$wm_pid" 2>/dev/null || true; fi
    for child in "${children[@]}"; do kill "$child" 2>/dev/null || true; done
}
trap cleanup EXIT

# Report a failed observation and let the exit trap clean up.
fail() {
    printf '%s\n' "$1" >&2
    exit 1
}

# Poll the supplied condition for a bounded number of X11 round trips.
wait_for() {
    for ((attempt = 0; attempt < 75; attempt++)); do
        if "$@"; then return 0; fi
        sleep .12
    done
    return 1
}

# Identify the first visible fixture window with an exact title.
window_named() { xdotool search --onlyvisible --name "^$1$" 2>/dev/null | sed -n '1p'; }
# Wait for the window manager to publish its support window.
wm_ready() { xprop -root _NET_SUPPORTING_WM_CHECK | grep -q 'window id #'; }
# Check that the mapped panel starts within the virtual display.
panel_on_screen() {
    local panel
    panel=$(window_named ClipboardPal) || return 1
    xwininfo -id "$panel" | awk '
        /Absolute upper-left X:/ { x = $NF }
        /Absolute upper-left Y:/ { y = $NF }
        /Map State: IsViewable/ { visible = 1 }
        END { exit !(visible && x >= 0 && x < 1280 && y >= 0 && y < 800) }'
}
# Read back the selection as an independent clipboard client.
clipboard_is() { [[ $(timeout 1 xclip -out -selection clipboard -target UTF8_STRING 2>/dev/null) == "$1" ]]; }
# Check whether the expected synthetic clip has reached persistent history.
history_hash() { grep -Fq "$1" "$CLIPBOARDPAL_DATA_DIR/history.json"; }
# Verify which GTK text field received the paste.
field_is() { [[ -f $work/field-$1 ]] && grep -Fxq "$2" "$work/field-$1"; }
# Wait for the original target window to disappear from X11.
target_closed() { ! xwininfo -id "$target" >/dev/null 2>&1; }

# Restore the fixture target before invoking the next global shortcut.
reopen_panel() {
    xdotool windowactivate --sync "$target"
    xdotool key --clearmodifiers super+shift+F8
    wait_for panel_on_screen || fail 'The global hotkey did not reopen ClipboardPal.'
    xdotool windowactivate --sync "$(window_named ClipboardPal)"
}

# Hold focus processing until the fixture has induced the requested race.
select_with_paused_manager() {
    xdotool type --clearmodifiers "$1"
    kill -STOP "$wm_pid"
    printf '%s' "$2" > "$work/race-command"
    mv "$work/race-command" "$work/armed-race"
    xdotool key --clearmodifiers Return
    wait_for test -f "$work/$2-ready" || fail "Could not induce $2 before the window manager processed the focus request."
}

first='clipboardpal-synthetic-restore-A'
second='clipboardpal-synthetic-closed-target'
incoming='clipboardpal-synthetic-from-gtk'
overwrite_card='clipboardpal-synthetic-before-overwrite'
replacement='clipboardpal-synthetic-new-owner'
grabbed_card='clipboardpal-synthetic-keyboard-grab'
mkdir -p "$CLIPBOARDPAL_DATA_DIR"
printf '%s\n' '{"SchemaVersion":3,"PermissionAccessibility":true,"PermissionClipboardRead":true,"ClipboardMonitoringEnabled":true,"HidePopupAfterPaste":true,"ShowTrayIcon":false,"Hotkey":{"Meta":true,"Shift":true,"KeyName":"F8"}}' \
    > "$CLIPBOARDPAL_DATA_DIR/settings.json"
python3 - "$CLIPBOARDPAL_DATA_DIR/history.json" "$first" "$second" "$overwrite_card" "$grabbed_card" <<'PY'
from datetime import datetime, timezone
from hashlib import sha256
import json
from pathlib import Path
import sys
from uuid import uuid4

items = [{"Id": str(uuid4()), "Type": "text", "Text": text,
          "Hash": sha256(text.encode()).hexdigest().upper(),
          "CreatedAt": datetime.now(timezone.utc).isoformat()} for text in sys.argv[2:]]
Path(sys.argv[1]).write_text(json.dumps(items))
PY

openbox --sm-disable > "$work/wm.log" 2>&1 &
wm_pid=$!
children+=("$wm_pid")
wait_for wm_ready || fail 'Openbox did not start.'
python3 "$fixture" "$work" > "$work/fixture.log" 2>&1 &
children+=("$!")
wait_for window_named 'ClipboardPal test field A' >/dev/null || fail 'GTK field A did not start.'
wait_for window_named 'ClipboardPal test field B' >/dev/null || fail 'GTK field B did not start.'
target=$(window_named 'ClipboardPal test field A')
other=$(window_named 'ClipboardPal test field B')
python3 "$grab_fixture" "$work" "$target" "$other" "$wm_pid" "$replacement" > "$work/grab.log" 2>&1 &
grab_pid=$!
children+=("$grab_pid")
wait_for test -f "$work/race-observer-ready" || fail 'The X11 focus observer did not start.'
xdotool windowactivate --sync "$target"
"$binary" --show-panel > "$work/app.log" 2>&1 &
children+=("$!")
wait_for panel_on_screen || fail 'ClipboardPal did not show its panel.'

failures=0
printf '%s' "$incoming" > "$work/copy"
wait_for clipboard_is "$incoming" || fail 'GTK did not publish its synthetic text.'
expected_hash=$(printf '%s' "$incoming" | sha256sum | cut -d ' ' -f 1 | tr '[:lower:]' '[:upper:]')
if wait_for history_hash "$expected_hash"; then
    printf '%s\n' 'GTK clipboard text was recorded in history.'
else
    printf '%s\n' 'GTK clipboard text did not reach persisted history.' >&2
    failures=1
fi

panel=$(window_named ClipboardPal)
xdotool windowactivate --sync "$panel"
xdotool type --clearmodifiers "$first"
xdotool key --clearmodifiers Return
wait_for clipboard_is "$first" || fail 'The selected card did not reach the X clipboard.'
if wait_for field_is A "$first"; then
    printf '%s\n' 'The selected history card was pasted into GTK field A.'
else
    printf '%s\n' 'The selected history card did not reach GTK field A.' >&2
    failures=1
fi
[[ ! -s $work/field-B ]] || fail 'GTK field B received unintended text.'

reopen_panel
cp "$work/field-A" "$work/field-A-before-overwrite"
select_with_paused_manager "$overwrite_card" overwrite
sleep .4
if cmp -s "$work/field-A" "$work/field-A-before-overwrite" && [[ ! -s $work/field-B ]] && clipboard_is "$replacement"; then
    printf '%s\n' 'An external clipboard replacement stayed in the clipboard and was not pasted.'
else
    printf '%s\n' 'An external clipboard replacement was pasted or overwritten.' >&2
    cmp -s "$work/field-A" "$work/field-A-before-overwrite" || printf '%s\n' 'GTK field A changed during the clipboard overwrite.' >&2
    [[ ! -s $work/field-B ]] || printf '%s\n' 'GTK field B changed during the clipboard overwrite.' >&2
    clipboard_is "$replacement" || printf '%s\n' 'The external replacement was no longer the clipboard value.' >&2
    failures=1
fi

reopen_panel
select_with_paused_manager "$grabbed_card" grab
sleep .4
touch "$work/observer-stop"
wait "$grab_pid"
if [[ ! -f $work/unexpected-paste-key ]] && clipboard_is "$grabbed_card"; then
    printf '%s\n' 'An active foreign keyboard grab received no paste key and the clipboard was preserved.'
else
    printf '%s\n' 'An active foreign keyboard grab intercepted the paste key or the clipboard was lost.' >&2
    failures=1
fi

reopen_panel
touch "$work/close-A"
wait_for target_closed || fail 'GTK field A did not close.'

xdotool type --clearmodifiers "$second"
xdotool key --clearmodifiers Return
wait_for clipboard_is "$second" || fail 'Clipboard text was lost when the target closed.'
# Allow the bounded focus-restoration attempt and any resulting keyboard event to finish.
sleep .5
[[ ! -s $work/field-B ]] || fail 'The lost target redirected the paste to GTK field B.'
clipboard_is "$second" || fail 'The lost target changed the clipboard contents.'
printf '%s\n' 'The closed target preserved the clipboard and did not paste into GTK field B.'
exit "$failures"
SMOKE
