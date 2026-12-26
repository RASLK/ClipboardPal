#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")/../.."
scratch="$(mktemp -d)"
trap 'rm -rf -- "$scratch"' EXIT

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true

cat > "$scratch/nuget.config" <<'EOF'
<configuration>
  <packageSources>
    <clear />
  </packageSources>
</configuration>
EOF

project=benchmarks/history/HistoryBenchmark.csproj
artifacts=("-p:UseArtifactsOutput=true" "-p:ArtifactsPath=$scratch/build")

dotnet --version
if ! dotnet restore "$project" "${artifacts[@]}" --configfile "$scratch/nuget.config" \
    -p:NuGetAudit=false --disable-build-servers > "$scratch/restore.log" 2>&1; then
    printf 'Offline restore failed. The benchmark requires the existing Core package cache.\n' >&2
    exit 1
fi

if ! dotnet build "$project" -c Release "${artifacts[@]}" --no-restore \
    --disable-build-servers > "$scratch/build.log" 2>&1; then
    printf 'Release build failed.\n' >&2
    awk '/error [A-Z]+[0-9]+:/ { sub(/^.*error /, "error "); sub(/ \[.*$/, ""); print }' "$scratch/build.log" |
        sort -u >&2
    exit 1
fi

dotnet "$scratch/build/bin/HistoryBenchmark/release/HistoryBenchmark.dll" "$@"
