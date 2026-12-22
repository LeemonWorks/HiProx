#!/usr/bin/env bash
# Shared verification for a packaged HiProx macOS phase-one app.
# Usage: bash macos/verify-packaged.sh arm64|x64 <zip> [stage-directory]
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
zip=${2:?Pass the packaged ZIP path.}
[[ -f $zip ]] || { echo "Missing package: $zip" >&2; exit 2; }
[[ -f $zip.sha256 ]] || { echo "Missing checksum: $zip.sha256" >&2; exit 2; }
stage=${3:-$(mktemp -d "${TMPDIR:-/tmp}/hiprox-verify.XXXXXX")}
mkdir -p "$stage"
stage=$(cd "$stage" && pwd)
verification="$root/verification"
mkdir -p "$verification"

[[ $(uname -s) == Darwin ]] || { echo "Package verification requires macOS." >&2; exit 2; }
[[ $(uname -m) == "$machine" ]] || { echo "Verify the $1 package on a native $machine Mac." >&2; exit 2; }

echo "Verifying $(basename "$zip") on macOS $(sw_vers -productVersion) build $(sw_vers -buildVersion) $machine"
(cd "$(dirname "$zip")" && shasum -a 256 -c "$(basename "$zip").sha256")
echo "SHA-256: $(shasum -a 256 "$zip" | cut -d' ' -f1)"

ditto -x -k "$zip" "$stage"
app="$stage/HiProx.Mac.app"
[[ -d $app ]] || { echo "Package has no HiProx.Mac.app." >&2; exit 1; }
executable=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")
[[ $(lipo -archs "$app/Contents/MacOS/$executable") == "$machine" ]] || { echo "App executable is not $machine." >&2; exit 1; }
[[ $(lipo -archs "$app/Contents/Helpers/hiprox-core") == "$machine" ]] || { echo "Bundled Core is not $machine." >&2; exit 1; }
codesign --verify --deep --strict "$app"
[[ -s $app/Contents/Resources/app.html ]] || { echo "Bundle has no rendered UI resource." >&2; exit 1; }

"$app/Contents/MacOS/$executable" --verify-initial-state 2>&1 | tee "$verification/startup.txt"
grep -F 'initial state received and empty home rendered' "$verification/startup.txt" >/dev/null

cd "$root"
dotnet run -c Release --project macos/Integration/HiProx.PhaseOne.Integration.csproj -- --verify-packaged-app "$app/Contents/MacOS/$executable" 2>&1 | tee "$verification/packaged-app.txt"
