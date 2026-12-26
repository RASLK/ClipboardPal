#!/usr/bin/env bash
# Run from the repository root on Linux. Only this process trusts the fixture's public certificate.
set -euo pipefail

dotnet build tests/linux/webdav/WebDavAcceptance.csproj -c Release
trust=$(mktemp -d)
trap 'rm -f "$trust/peer.crt"; rmdir "$trust"' EXIT
run_webdav_check() {
  SSL_CERT_FILE="$trust/peer.crt" SSL_CERT_DIR="$trust" \
    timeout -k 3 45 dotnet tests/linux/webdav/bin/Release/net10.0/WebDavAcceptance.dll "$@"
}
run_webdav_check --untrusted
run_webdav_check
test ! -e "$trust/peer.crt"
