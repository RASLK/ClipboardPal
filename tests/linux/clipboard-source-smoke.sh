#!/usr/bin/env bash
# Requires a Linux Release executable, Xvfb, xauth, Openbox, xdotool, xclip, xprop,
# XFixes, XRes 1.2 with libXRes.so.1, and Python 3 with the GTK 3 GObject bindings.
set -euo pipefail

if [[ $# != 1 || ! -x $1 ]]; then
    printf 'Usage: bash tests/linux/clipboard-source-smoke.sh /path/to/ClipboardPal\n' >&2
    exit 2
fi

binary=$(realpath "$1")
fixture=$(realpath "$(dirname "$0")/clipboard-source-fixture.py")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
export TMPDIR="$work/tmp"
mkdir "$TMPDIR"

env -u DISPLAY timeout -k 3 35 xvfb-run -a -s '-screen 0 1280x800x24 -nolisten tcp +extension XTEST' \
    bash -s -- "$binary" "$fixture" "$work" <<'SMOKE'
set -euo pipefail

binary=$1
fixture=$2
work=$3
export CLIPBOARDPAL_DATA_DIR="$work/profile"
export DOTNET_BUNDLE_EXTRACT_BASE_DIR="$work/extract"
export XDG_SESSION_TYPE=x11 GDK_BACKEND=x11 NO_AT_BRIDGE=1
unset WAYLAND_DISPLAY

children=()
app=''
# Resume the test app and reap every child even when an assertion fails.
cleanup() {
    if [[ -n $app ]]; then kill -CONT "$app" 2>/dev/null || true; fi
    for child in "${children[@]}"; do kill "$child" 2>/dev/null || true; done
    for child in "${children[@]}"; do wait "$child" 2>/dev/null || true; done
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# Report the failed contract and trigger cleanup.
fail() { printf '%s\n' "$1" >&2; exit 1; }
# Bound the wait for asynchronous ownership and history changes.
wait_for() {
    for attempt in {1..80}; do
        if "$@"; then return 0; fi
        sleep .05
    done
    return 1
}
# Resolve a visible synthetic source by its full title.
window_named() { xdotool search --onlyvisible --name "^$1$" 2>/dev/null | sed -n '1p'; }
# Check that the private window manager is ready.
wm_ready() { xprop -root _NET_SUPPORTING_WM_CHECK | grep -q 'window id #'; }
# Observe the value from a separate X11 consumer.
clipboard_is() { [[ $(timeout 1 xclip -out -selection clipboard -target UTF8_STRING 2>/dev/null) == "$1" ]]; }
# Read the current clipboard selection owner from the private server.
owner() { python3 "$fixture" owner; }
# Query persisted records for the fixture text and optional source.
history_count() { python3 "$fixture" count "$CLIPBOARDPAL_DATA_DIR/history.json" "$1" "${2:-}"; }
# Require exactly one match so duplicate notifications cannot pass unnoticed.
history_has_only_one_from() {
    local count
    count=$(history_count "$1" "$2" 2>/dev/null) && [[ $count == 1 ]]
}
# Verify that excluded text was never persisted.
require_no_record() {
    local count
    count=$(history_count "$1") || fail 'Could not read the synthetic history.'
    [[ $count == 0 ]] || fail "$2"
}
# Publish one request atomically and wait for both the GTK receipt and the external read.
copy_from() {
    local source=$1 text=$2
    rm -f -- "$work/done-$source"
    printf %s "$text" > "$work/next-$source"
    mv "$work/next-$source" "$work/copy-$source"
    wait_for test -f "$work/done-$source" || fail "GTK did not copy from $source."
    wait_for clipboard_is "$text" || fail "Clipboard contents did not match the synthetic copy from $source."
}

mkdir "$CLIPBOARDPAL_DATA_DIR"
printf '%s\n' '{"SchemaVersion":3,"PermissionAccessibility":true,"PermissionClipboardRead":true,"ClipboardMonitoringEnabled":true,"HidePopupAfterPaste":true,"ShowTrayIcon":false,"ExcludedApps":"privateclip","CaptureImages":false}' \
    > "$CLIPBOARDPAL_DATA_DIR/settings.json"
printf '%s\n' '[]' > "$CLIPBOARDPAL_DATA_DIR/history.json"

openbox --sm-disable > "$work/wm.log" 2>&1 &
children+=("$!")
wait_for wm_ready || fail 'Openbox did not start.'
python3 "$fixture" serve "$work" privateclip > "$work/private.log" 2>&1 &
private=$!
children+=("$private")
python3 "$fixture" serve "$work" ordinaryclip > "$work/ordinary.log" 2>&1 &
ordinary=$!
children+=("$ordinary")
wait_for window_named 'ClipboardPal synthetic source privateclip' >/dev/null || fail 'The excluded GTK source did not start.'
wait_for window_named 'ClipboardPal synthetic source ordinaryclip' >/dev/null || fail 'The permitted GTK source did not start.'
[[ $(cat "/proc/$private/comm") == privateclip && $(cat "/proc/$ordinary/comm") == ordinaryclip ]] \
    || fail 'The GTK sources did not expose distinct process names.'
private_window=$(window_named 'ClipboardPal synthetic source privateclip')
ordinary_window=$(window_named 'ClipboardPal synthetic source ordinaryclip')
xdotool windowactivate --sync "$private_window"

# Keep the fixture independent of clipboard atom initialization on a cold X server.
python3 "$fixture" init-atoms
HOME="$work" "$binary" --show-panel > "$work/app.log" 2>&1 &
app=$!
children+=("$app")
wait_for window_named ClipboardPal >/dev/null || fail 'ClipboardPal did not start.'
xdotool windowactivate --sync "$private_window"
sleep .5

# Pause the watcher until the foreground has changed without changing the selection owner.
kill -STOP "$app"
text='clipboardpal-synthetic-identical-private-and-ordinary'
copy_from privateclip "$text"
private_owner=$(owner)
xdotool windowactivate --sync "$ordinary_window"
[[ $(xdotool getactivewindow) == "$ordinary_window" ]] || fail 'The foreground switch did not settle.'
[[ $private_owner != 0 && $(owner) == "$private_owner" ]] || fail 'The clipboard owner changed with the foreground.'
kill -CONT "$app"

# Allow several 500 ms polls and the history write to complete.
sleep 1.7
kill -0 "$app" || fail 'ClipboardPal stopped before checking the exclusion.'
require_no_record "$text" 'The excluded GTK source made it into history after the focus switch.'
printf '%s\n' 'The excluded GTK source stayed out of history after the focus switch.'

copy_from ordinaryclip "$text"
ordinary_owner=$(owner)
[[ $ordinary_owner != 0 && $ordinary_owner != "$private_owner" ]] || fail 'The identical copy did not change owner.'
wait_for history_has_only_one_from "$text" ordinaryclip || fail 'The permitted owner did not archive the identical text.'
[[ $(history_count "$text") == 1 ]] || fail 'The identical text was archived with an unexpected source.'
printf '%s\n' 'The permitted GTK source archived the identical text once.'

# Change the owner twice between polls. The final owner is the same XID as before.
intermediate='clipboardpal-synthetic-private-churn-intermediate'
final='clipboardpal-synthetic-ordinary-churn-final'
kill -STOP "$app"
copy_from privateclip "$intermediate"
[[ $(owner) == "$private_owner" ]] || fail 'The intermediate clipboard owner did not match the excluded source.'
copy_from ordinaryclip "$final"
[[ $(owner) == "$ordinary_owner" ]] || fail 'The clipboard did not return to the original owner XID.'
kill -CONT "$app"
wait_for history_has_only_one_from "$final" ordinaryclip || fail 'The owner round trip hid the final ordinary copy.'
require_no_record "$intermediate" 'The intermediate excluded GTK copy made it into history.'
printf '%s\n' 'The X11 owner round trip advanced the capture generation and preserved the final ordinary copy.'
SMOKE
