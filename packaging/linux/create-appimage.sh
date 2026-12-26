#!/usr/bin/env bash
# Build a portable AppImage from a published ClipboardPal binary.
# Usage: ./create-appimage.sh <binary> <version> <output.AppImage> [icon.png]
set -euo pipefail

SRC_BIN="${1:?published binary}"
VERSION="${2:?version}"
OUT_APPIMAGE="${3:?output AppImage path}"
ICON_SRC="${4:-}"

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

APPDIR="${STAGE}/ClipboardPal.AppDir"
mkdir -p "${APPDIR}/usr/bin" "${APPDIR}/usr/share/icons/hicolor/256x256/apps"

cp "$SRC_BIN" "${APPDIR}/usr/bin/ClipboardPal"
chmod +x "${APPDIR}/usr/bin/ClipboardPal"

if [[ -n "$ICON_SRC" && -f "$ICON_SRC" ]]; then
  cp "$ICON_SRC" "${APPDIR}/clipboardpal.png"
  cp "$ICON_SRC" "${APPDIR}/usr/share/icons/hicolor/256x256/apps/clipboardpal.png"
fi

cat > "${APPDIR}/ClipboardPal.desktop" << EOF
[Desktop Entry]
Type=Application
Name=ClipboardPal
Comment=Cross-platform clipboard history
Exec=ClipboardPal
Icon=clipboardpal
Categories=Utility;Office;
Terminal=false
StartupNotify=true
EOF

mkdir -p "${APPDIR}/usr/share/applications"
cp "${APPDIR}/ClipboardPal.desktop" "${APPDIR}/usr/share/applications/ClipboardPal.desktop"

cat > "${APPDIR}/AppRun" << 'EOF'
#!/bin/bash
HERE="$(dirname "$(readlink -f "$0")")"
export PATH="${HERE}/usr/bin:${PATH}"
exec "${HERE}/usr/bin/ClipboardPal" "$@"
EOF
chmod +x "${APPDIR}/AppRun"

ARCH_NAME="x86_64"
TOOL="${STAGE}/appimagetool-${ARCH_NAME}.AppImage"
RUNTIME="${STAGE}/runtime-${ARCH_NAME}"
wget -q --timeout=30 --tries=3 -O "$TOOL" \
  "https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-${ARCH_NAME}.AppImage"
wget -q --timeout=30 --tries=3 -O "$RUNTIME" \
  "https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-${ARCH_NAME}"
printf '%s  %s\n' \
  ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0 "$TOOL" \
  2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d "$RUNTIME" \
  | sha256sum --check --strict -
chmod +x "$TOOL"

mkdir -p "$(dirname "$OUT_APPIMAGE")"
# Extracted mode avoids FUSE requirement on some CI runners.
VERSION="$VERSION" ARCH="$ARCH_NAME" "$TOOL" --appimage-extract-and-run \
  --runtime-file "$RUNTIME" "$APPDIR" "$OUT_APPIMAGE"
chmod +x "$OUT_APPIMAGE"
# Check the actual embedded files without installing or starting ClipboardPal.
OUT_APPIMAGE="$(realpath "$OUT_APPIMAGE")"
(cd "$STAGE" && "$OUT_APPIMAGE" --appimage-extract >/dev/null)
test -x "${STAGE}/squashfs-root/AppRun"
cmp "$SRC_BIN" "${STAGE}/squashfs-root/usr/bin/ClipboardPal"
echo "Created $OUT_APPIMAGE"
ls -lh "$OUT_APPIMAGE"
