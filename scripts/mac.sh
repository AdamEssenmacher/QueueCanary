#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
command=${1:-build}
case "$command" in
    build|install|run|live|live-smoke|smoke|prepare|host-smoke) ;;
    *) echo 'Usage: scripts/mac.sh [prepare|build|install|run|live|live-smoke|smoke|host-smoke]' >&2; exit 2 ;;
esac
oahu="$PWD/external/oahu"
runtime="$PWD/artifacts/runtime"
project=src/QueueCanary.macOS
links="$project/Screens/.oahu"
config=${CONFIGURATION:-Debug}
if [[ "$command" == install ]]; then config=Release; fi
if [[ ! -f "$oahu/src/swift/build-xcframeworks.sh" ]]; then
    echo 'Initialize OAHU with git submodule update --init --recursive' >&2
    exit 1
fi
mkdir -p artifacts "$links"
stamp="$(git -C "$oahu" rev-parse HEAD) $(xcodebuild -version | tail -1)"
if [[ ! -f "$runtime/OahuRuntime.xcframework/Info.plist" ||
      ! -f "$runtime/OahuSwiftUI.xcframework/Info.plist" ||
      "$(cat artifacts/runtime.version 2>/dev/null || true)" != "$stamp" ]]; then
    bash "$oahu/src/swift/build-xcframeworks.sh" "$runtime" 0.0.0 macos
    echo "$stamp" > artifacts/runtime.version
fi
for name in OahuRuntime OahuSwiftUI; do
    link="$links/$name.xcframework"
    target="$runtime/$name.xcframework"
    if [[ "$(readlink "$link" || true)" != "$target" ]]; then
        ln -sfn "$target" "$link"
    fi
done
if [[ "$command" == prepare ]]; then exit 0; fi
if [[ "$command" == host-smoke ]]; then
    cd "$oahu"
    smoke=tests/macos/AdamE.Oahu.macOS.Smoke
    dotnet build "$smoke" -c Release -r osx-arm64 "-p:OahuSwiftRuntimeFolder=$runtime"
    app="$smoke/bin/Release/net11.0-macos/osx-arm64/AdamE.Oahu.macOS.Smoke.app"
    codesign --verify --deep --strict "$app"
    exec bash tests/macos/run-smoke.sh "$app" 'PASS macOS host smoke'
fi

dotnet build "$project" -c "$config"
app="$project/bin/$config/net11.0-macos/osx-arm64/QueueCanary.app"
codesign --verify --deep --strict "$app"
case "$command" in
    install)
        mkdir -p "$HOME/Applications"
        destination="$HOME/Applications/QueueCanary.app"
        if [[ -e "$destination" || -L "$destination" ]]; then
            if [[ -L "$destination" || "$(plutil -extract CFBundleIdentifier raw "$destination/Contents/Info.plist")" != com.adamessenmacher.QueueCanary ]]; then
                echo "Unexpected app at $destination. Installation stopped." >&2
                exit 1
            fi
            if pgrep -x QueueCanary >/dev/null; then
                echo "Quit QueueCanary with Command-Q before updating." >&2
                exit 1
            fi
        fi
        backup=""
        staging="$(mktemp -d "$HOME/Applications/.QueueCanary.XXXXXX")"
        ditto "$app" "$staging/QueueCanary.app"
        codesign --verify --deep --strict "$staging/QueueCanary.app"
        if [[ -d "$destination" ]]; then
            backup="$(mktemp -d "$PWD/artifacts/previous.XXXXXX")"
            mv "$destination" "$backup/QueueCanary.app"
            echo "Previous build saved in $backup"
        fi
        if ! mv "$staging/QueueCanary.app" "$destination"; then
            if [[ -n "${backup:-}" ]]; then mv "$backup/QueueCanary.app" "$destination"; fi
            exit 1
        fi
        rmdir "$staging"
        echo "Installed $destination"
        ;;
    live) open "$app" --args --live ;;
    live-smoke)
        log=artifacts/live-smoke.log
        SMOKE_TIMEOUT_SECONDS=285 bash "$oahu/tests/macos/run-smoke.sh" "$app" 'PASS QueueCanary live' --live --live-smoke | tee "$log"
        grep -Fxq 'PASS popover limit 8' "$log"
        for surface in dashboard popover; do
            grep -q "^Swift live $surface " "$log" || { echo "Missing live $surface" >&2; exit 1; }
        done
        ;;
    run) open "$app" --args --demo ;;
    smoke)
        log=artifacts/host-smoke.log
        SMOKE_TIMEOUT_SECONDS=60 bash "$oahu/tests/macos/run-smoke.sh" "$app" 'PASS QueueCanary host' --smoke | tee "$log"
        for message in 'Swift popover 0' 'Swift dashboard 1' 'Swift popover 2' 'Swift dashboard 52' 'PASS project route' 'PASS distinct status routes' 'PASS watchlist selection' 'PASS background selection' 'PASS other jobs selection' 'PASS table selection' 'PASS change filter' 'Swift dashboard 53 opened on All jobs' 'PASS change followed' 'PASS bird states' 'Retained closed Swift models: 0'; do
            grep -Fxq "$message" "$log" || { echo "Missing update: $message" >&2; exit 1; }
        done
        echo 'PASS SwiftUI received state in both surfaces and replayed it on reopen'
        ;;
    build) echo "Built $app" ;;
esac
