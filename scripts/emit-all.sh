#!/bin/bash
# Builds the eight contracts against the OAHU commit in build/oahu-pins.txt and runs its Swift, Kotlin, Vala and Qt
# emitters over them. Nothing native is compiled. Needs git and the .NET SDK. Runs on Linux and macOS.
set -euo pipefail
cd "$(dirname "$0")/.."
pins=build/oahu-pins.txt
lines=$(grep -v '^#' "$pins" | grep -c . || true)
read -r branch commit < <(grep -v '^#' "$pins" | grep . || true) || true
if [[ "$lines" != 1 || ! "${branch:-}" =~ ^[a-z0-9-]+$ || ! "${commit:-}" =~ ^[0-9a-f]{40}$ ]]; then
    echo "$pins must hold one line: a branch name and a full commit." >&2
    exit 1
fi

# A checkout beside the submodule, which stays where it is pinned.
checkout="$PWD/artifacts/oahu/$branch"
if [[ ! -d "$checkout/.git" || "$(git -C "$checkout" rev-parse HEAD 2>/dev/null || true)" != "$commit" ]]; then
    rm -rf "$checkout"
    mkdir -p "$checkout"
    git -C "$checkout" init -q
    GIT_TERMINAL_PROMPT=0 git -C "$checkout" fetch -q --depth 1 "$(git config -f .gitmodules submodule.external/oahu.url)" "$commit"
    git -C "$checkout" checkout -q --detach FETCH_HEAD
fi
echo "OAHU $branch at $(git -C "$checkout" rev-parse HEAD)"

# The contract files with Core only, so that checkout's analyzer judges them first. Not incremental: the last
# build here may have used another OAHU.
dotnet build build/Contracts.Check.csproj -c Release --no-incremental "-p:OahuRoot=$checkout/src/"
dotnet build "$checkout/src/build/AdamE.Oahu.Build/AdamE.Oahu.Build.csproj" -c Release
built="$PWD/build/bin/Release/net11.0"
out="$PWD/artifacts/emitters"
rm -rf "$out"
dotnet exec "$checkout/src/build/AdamE.Oahu.Build/bin/Release/net11.0/AdamE.Oahu.Build.dll" \
    --assembly "$built/QueueCanary.Contracts.Check.dll" \
    --reference "$built/QueueCanary.Core.dll" --reference "$built/AdamE.Oahu.dll" \
    --swift-out "$out/swift" --swift-module Screens \
    --kotlin-out "$out/kotlin" --kotlin-package dev.queuecanary.screens \
    --vala-out "$out/vala" --vala-namespace QueueCanary \
    --qt-out "$out/qt" --qt-module QueueCanary

# An emitter that wrote nothing for a contract did not accept it.
for language in swift kotlin vala qt; do
    for contract in Shell Glance Changes Jobs Usage Preferences Setup Diagnostics; do
        if [[ -z "$(find "$out/$language" -type f -name "$contract.*")" ]]; then
            echo "The $language emitter wrote no file for $contract." >&2
            exit 1
        fi
    done
done
echo 'PASS emitters accept the contracts'
