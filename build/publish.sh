#!/usr/bin/env bash
# Publishes self-contained, single-file releases of the messenger.
#
#   build/publish.sh                 # all six RIDs
#   build/publish.sh linux-x64       # just one
#   VERSION=0.2.0 build/publish.sh   # override the version baked into the binaries
#
# Without VERSION the version in the repository's VERSION file is used.
#
# Artifacts land in artifacts/. macOS .app bundles are only produced on macOS
# (icns and codesign need macOS tools); elsewhere the osx RIDs are zipped as-is.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PROJECT="$ROOT/src/LanMessenger.App/LanMessenger.App.csproj"
VERSION="${VERSION:-$(tr -d '[:space:]' < "$ROOT/VERSION")}"
WORK="$ROOT/build/out"
ARTIFACTS="$ROOT/artifacts"
ICON_PNG="$ROOT/build/assets/lanmessenger.png"

RIDS=("$@")
if [ ${#RIDS[@]} -eq 0 ]; then
    RIDS=(win-x64 win-arm64 linux-x64 linux-arm64 osx-x64 osx-arm64)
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
    local rid=$1 out="$WORK/$rid" zip="$ARTIFACTS/LanMessenger-$VERSION-$rid.zip"
    rm -f "$zip"
    (cd "$out" && zip -qr "$zip" .)
    echo "  $zip"
}

package_linux() {
    local rid=$1 out="$WORK/$rid"
    local stage
    stage="$(mktemp -d)"
    local pkg="$stage/LanMessenger-$VERSION-$rid"
    mkdir -p "$pkg"
    cp -r "$out"/. "$pkg"/
    cp "$ROOT/build/linux/lanmessenger.desktop" "$pkg/LanMessenger.desktop"
    cp "$ICON_PNG" "$pkg/lanmessenger.png"
    chmod +x "$pkg/LanMessenger"
    local tar="$ARTIFACTS/LanMessenger-$VERSION-$rid.tar.gz"
    rm -f "$tar"
    tar -czf "$tar" -C "$stage" "LanMessenger-$VERSION-$rid"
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
        local plain="$ARTIFACTS/LanMessenger-$VERSION-$rid.tar.gz"
        rm -f "$plain"
        tar -czf "$plain" -C "$out" .
        rm -rf "$stage"
        echo "  $plain"
        return
    fi

    mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
    cp -r "$out"/. "$app/Contents/MacOS"/
    chmod +x "$app/Contents/MacOS/LanMessenger"
    sed "s/__VERSION__/$VERSION/g" "$ROOT/build/macos/Info.plist" > "$app/Contents/Info.plist"

    local iconset="$stage/LanMessenger.iconset"
    mkdir -p "$iconset"
    for size in 16 32 64 128 256 512; do
        sips -z "$size" "$size" "$ICON_PNG" --out "$iconset/icon_${size}x${size}.png" >/dev/null
        sips -z "$((size * 2))" "$((size * 2))" "$ICON_PNG" --out "$iconset/icon_${size}x${size}@2x.png" >/dev/null
    done
    iconutil -c icns "$iconset" -o "$app/Contents/Resources/LanMessenger.icns"

    # Ad-hoc signature: enough for the app to run, not notarised for Gatekeeper. The identifier is
    # pinned to the bundle id on purpose: macOS keys the Local Network permission (and other TCC
    # entries) to the bundle identifier and signature, so an app that changes identity on every
    # build silently loses its permission.
    codesign --force --deep --sign - --identifier org.lanmessenger.LanMessenger "$app" >/dev/null 2>&1 \
        || echo "  ! ad-hoc codesign failed" >&2

    local zip="$ARTIFACTS/LanMessenger-$VERSION-$rid.zip"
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
