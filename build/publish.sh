#!/usr/bin/env bash
# Publishes self-contained, single-file releases of the messenger.
#
#   build/publish.sh                 # all five RIDs
#   build/publish.sh linux-x64       # just one
#   VERSION=0.2.0 build/publish.sh   # override the version baked into the binaries
#
# Artifacts land in artifacts/. macOS .app bundles are only produced on macOS
# (icns and codesign need macOS tools); elsewhere the osx RIDs are zipped as-is.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/src/Messenger.App/Messenger.App.csproj"
VERSION="${VERSION:-0.1.0}"
WORK="$ROOT/build/out"
ARTIFACTS="$ROOT/artifacts"
ICON_PNG="$ROOT/build/assets/messenger.png"

RIDS=("$@")
if [ ${#RIDS[@]} -eq 0 ]; then
    RIDS=(win-x64 win-arm64 linux-x64 osx-x64 osx-arm64)
fi

mkdir -p "$ARTIFACTS"

publish() {
    local rid=$1 out="$WORK/$rid"
    rm -rf "$out"
    # A RID restore expands the committed packages.lock.json with per-RID
    # sections; write this one to obj/ instead so publishing never edits it.
    dotnet restore "$PROJECT" -r "$rid" \
        -p:NuGetLockFilePath=obj/publish.lock.json
    dotnet publish "$PROJECT" \
        -c Release -r "$rid" --self-contained true \
        -p:Version="$VERSION" \
        -p:PublishSingleFile=true \
        -p:IncludeNativeLibrariesForSelfExtract=true \
        -p:EnableCompressionInSingleFile=true \
        -p:DebugType=embedded \
        --no-restore \
        -o "$out"
    echo "  published $rid ($(du -sh "$out" | cut -f1))"
}

package_windows() {
    local rid=$1 out="$WORK/$rid" zip="$ARTIFACTS/Messenger-$VERSION-$rid.zip"
    rm -f "$zip"
    (cd "$out" && zip -qr "$zip" .)
    echo "  $zip"
}

package_linux() {
    local rid=$1 out="$WORK/$rid"
    local stage
    stage="$(mktemp -d)"
    local pkg="$stage/Messenger-$VERSION-$rid"
    mkdir -p "$pkg"
    cp -r "$out"/. "$pkg"/
    cp "$ROOT/build/linux/messenger.desktop" "$pkg/Messenger.desktop"
    cp "$ICON_PNG" "$pkg/messenger.png"
    chmod +x "$pkg/Messenger"
    local tar="$ARTIFACTS/Messenger-$VERSION-$rid.tar.gz"
    rm -f "$tar"
    tar -czf "$tar" -C "$stage" "Messenger-$VERSION-$rid"
    rm -rf "$stage"
    echo "  $tar"
}

package_macos() {
    local rid=$1 out="$WORK/$rid"
    local stage app
    stage="$(mktemp -d)"
    app="$stage/LAN Messenger.app"

    if [ "$(uname -s)" != "Darwin" ]; then
        echo "  ! not on macOS: zipping $rid without a .app bundle" >&2
        local plain="$ARTIFACTS/Messenger-$VERSION-$rid.tar.gz"
        rm -f "$plain"
        tar -czf "$plain" -C "$out" .
        rm -rf "$stage"
        echo "  $plain"
        return
    fi

    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp -r "$out"/. "$app/Contents/MacOS"/
    chmod +x "$app/Contents/MacOS/Messenger"
    sed "s/__VERSION__/$VERSION/g" "$ROOT/build/macos/Info.plist" > "$app/Contents/Info.plist"

    local iconset="$stage/Messenger.iconset"
    mkdir -p "$iconset"
    for size in 16 32 64 128 256 512; do
        sips -z "$size" "$size" "$ICON_PNG" --out "$iconset/icon_${size}x${size}.png" >/dev/null
        sips -z "$((size * 2))" "$((size * 2))" "$ICON_PNG" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$iconset" -o "$app/Contents/Resources/Messenger.icns"

    # Ad-hoc signature: enough for the app to run, not notarised for Gatekeeper.
    codesign --force --deep --sign - "$app" >/dev/null 2>&1 || echo "  ! ad-hoc codesign failed" >&2

    local zip="$ARTIFACTS/Messenger-$VERSION-$rid.zip"
    rm -f "$zip"
    ditto -c -k --sequesterRsrc --keepParent "$app" "$zip"
    rm -rf "$stage"
    echo "  $zip"
}

for rid in "${RIDS[@]}"; do
    echo "== $rid"
    publish "$rid"
    case "$rid" in
        win-*) package_windows "$rid" ;;
        linux-*) package_linux "$rid" ;;
        osx-*) package_macos "$rid" ;;
        *) echo "  ! no packager for $rid" >&2 ;;
    esac
done

echo
echo "Artifacts in $ARTIFACTS:"
ls -1sh "$ARTIFACTS" | sed 's/^/  /'
