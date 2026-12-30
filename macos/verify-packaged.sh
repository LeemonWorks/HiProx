#!/usr/bin/env bash
# Shared verification for a packaged HiProx macOS phase-one app.
# Usage: bash macos/verify-packaged.sh arm64|x64 <dmg-or-zip> [stage-directory]
# Re-checks SHA-256, Mach-O architecture, ad-hoc signature, the packaged app's
# initial WKWebView state and the packaged-app integration contract. Logs land in
# verification/packaged-app.txt next to the startup log.
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
case "${1:-}" in
    arm64) machine=arm64 ;;
    x64)   machine=x86_64 ;;
    *) echo "Usage: bash macos/verify-packaged.sh arm64|x64 <zip> [stage-directory]" >&2; exit 2 ;;
esac
package=${2:?Pass the packaged DMG or ZIP path.}
[[ -f $package ]] || { echo "Missing package: $package" >&2; exit 2; }
[[ -f $package.sha256 ]] || { echo "Missing checksum: $package.sha256" >&2; exit 2; }
stage=${3:-$(mktemp -d "${TMPDIR:-/tmp}/hiprox-verify.XXXXXX")}
mkdir -p "$stage"
stage=$(cd "$stage" && pwd)
verification="$root/verification"
mkdir -p "$verification"

[[ $(uname -s) == Darwin ]] || { echo "Package verification requires macOS." >&2; exit 2; }
[[ $(uname -m) == "$machine" ]] || { echo "Verify the $1 package on a native $machine Mac." >&2; exit 2; }

echo "Verifying $(basename "$package") on macOS $(sw_vers -productVersion) build $(sw_vers -buildVersion) $machine"
(cd "$(dirname "$package")" && shasum -a 256 -c "$(basename "$package").sha256")
echo "SHA-256: $(shasum -a 256 "$package" | cut -d' ' -f1)"

app="$stage/HiProx.Mac.app"
case "$package" in
    *.dmg)
        (
            mountpoint=$(mktemp -d "$stage/.hiprox-mount.XXXXXX")
            hdiutil attach "$package" -readonly -nobrowse -mountpoint "$mountpoint"
            trap 'hdiutil detach "$mountpoint"; if [[ -d $mountpoint ]]; then rmdir "$mountpoint"; fi' EXIT
            test "$(readlink "$mountpoint/Applications")" = /Applications
            cmp "$root/macos/安装与使用说明.txt" "$mountpoint/安装与使用说明.txt"
            test -d "$mountpoint/Applications"
            echo "PASS: mounted DMG, Applications link and installation guide verified."
            guide="$mountpoint/打不开？打开隐私与安全性.webloc"
            test "$(/usr/libexec/PlistBuddy -c 'Print :URL' "$guide")" = "x-apple.systempreferences:com.apple.settings.PrivacySecurity.extension"
            test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleIconFile' "$mountpoint/HiProx.app/Contents/Info.plist")" = HiProx.icns
            iconutil -c iconset "$mountpoint/HiProx.app/Contents/Resources/HiProx.icns" -o "$stage/verified.iconset"
            test -s "$stage/verified.iconset/icon_512x512@2x.png"
            test -s "$stage/verified.iconset/icon_16x16.png"
            echo "PASS: HiProx.app icon decoded at 16 and 1024 pixels; Privacy & Security shortcut URL verified."
            ditto "$mountpoint/HiProx.app" "$app"
        )
        ;;
    *.zip) ditto -x -k "$package" "$stage" ;;
    *) echo "Expected a DMG or ZIP package." >&2; exit 2 ;;
esac
[[ -d $app ]] || { echo "Package has no HiProx.Mac.app." >&2; exit 1; }
executable=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")
[[ $(lipo -archs "$app/Contents/MacOS/$executable") == "$machine" ]] || { echo "App executable is not $machine." >&2; exit 1; }
[[ $(lipo -archs "$app/Contents/Helpers/hiprox-core") == "$machine" ]] || { echo "Bundled Core is not $machine." >&2; exit 1; }
if [[ $package == *.dmg ]]; then
    image_path="$(cd "$(dirname "$package")" && pwd)/$(basename "$package")"
    "$app/Contents/MacOS/$executable" --verify-update-image "$image_path" &
    verifier=$!
    (sleep 120; if kill -0 "$verifier" 2>/dev/null; then
        /usr/bin/sample "$verifier" 2 -file "$verification/update-sample.txt" || true
        kill -KILL "$verifier" 2>/dev/null || true
    fi) &
    watchdog=$!
    result=0
    wait "$verifier" || result=$?
    kill "$watchdog" 2>/dev/null || true
    wait "$watchdog" 2>/dev/null || true
    if ((result != 0)); then exit "$result"; fi
    test -s "$app/Contents/Resources/Country.mmdb"
    [[ $(lipo -archs "$app/Contents/Helpers/hiprox-tun") == "$machine" ]] || exit 1
fi
codesign --verify --deep --strict "$app"
minimum=$(/usr/libexec/PlistBuddy -c 'Print :LSMinimumSystemVersion' "$app/Contents/Info.plist")
[[ $minimum == 15.0 || $minimum == 15.0.0 ]] || { echo "Unexpected deployment target: $minimum" >&2; exit 1; }
for binary in "$app/Contents/MacOS/$executable" "$app/Contents/Helpers/hiprox-core"; do
    echo "Checking macOS deployment target for $binary"
    otool -l "$binary" | awk '
        $1 == "cmd" { legacy = ($2 == "LC_VERSION_MIN_MACOSX") }
        $1 == "minos" || (legacy && $1 == "version") {
            print "Minimum macOS", $2
            count++
            split($2, version, /[.]/)
            if (version[1] > 15 || (version[1] == 15 && (version[2] + 0 > 0 || version[3] + 0 > 0))) invalid = 1
        }
        END { if (!count || invalid) exit 1 }
    '
done
[[ -s $app/Contents/Resources/app.html ]] || { echo "Bundle has no rendered UI resource." >&2; exit 1; }
cmp "$root/macos/CHANGELOG.md" "$app/Contents/Resources/CHANGELOG.md"
cmp "$root/macos/THIRD_PARTY_NOTICES.md" "$app/Contents/Resources/THIRD_PARTY_NOTICES.md"
echo "PASS: macOS changelog and third-party notices match the packaged resources."

"$app/Contents/MacOS/$executable" --verify-initial-state > "$verification/startup.txt" 2>&1 &
startup_pid=$!
(
    sleep 45
    if kill -0 "$startup_pid" 2>/dev/null; then
        /usr/bin/sample "$startup_pid" 2 -file "$verification/startup-sample.txt"
    fi
) &
sampler=$!
startup_result=0
wait "$startup_pid" || startup_result=$?
kill "$sampler" 2>/dev/null || true
wait "$sampler" 2>/dev/null || true
cat "$verification/startup.txt"
if ((startup_result != 0)); then
    if [[ -f "$verification/startup-sample.txt" ]]; then head -n 65 "$verification/startup-sample.txt"; fi
    exit "$startup_result"
fi
if [[ $package == *.dmg ]]; then
    grep -F 'AppKit backup save and open controls with a temporary file round trip' "$verification/startup.txt" >/dev/null
fi
grep -F 'initial state received and empty home rendered' "$verification/startup.txt" >/dev/null

cd "$root"
dotnet run -c Release --project macos/Integration/HiProx.PhaseOne.Integration.csproj -- --verify-packaged-app "$app/Contents/MacOS/$executable" 2>&1 | tee "$verification/packaged-app.txt"

if [[ $package == *.dmg ]]; then
    dotnet run -c Release --project macos/Integration/HiProx.PhaseOne.Integration.csproj -- --verify-isolated-tun "$app/Contents/Helpers/hiprox-core" 2>&1 | tee "$verification/tun.txt"
fi
