#!/usr/bin/env bash
set -euo pipefail

root=$(cd "$(dirname "$0")/.." && pwd)
case "${1:-}" in
    arm64) rid=osx-arm64; machine=arm64; goarch=arm64 ;;
    x64)   rid=osx-x64; machine=x86_64; goarch=amd64 ;;
    *) echo "Usage: bash macos/package.sh arm64|x64 [output-directory]" >&2; exit 2 ;;
esac
if [[ $(uname -s) != Darwin || $(uname -m) != "$machine" ]]; then
    echo "Build $rid on a native $machine macOS host." >&2
    exit 2
fi

output=${2:-"$root/macos/dist"}
mkdir -p "$output"
output=$(cd "$output" && pwd)
temp=$(mktemp -d "${TMPDIR:-/tmp}/hiprox-mac.XXXXXX")
trap 'rm -f "$temp/app.html" "$temp/hiprox-core"; rmdir "$temp"' EXIT
export GOTOOLCHAIN=local GOWORK=off GOFLAGS=
export GOOS=darwin GOARCH="$goarch" CGO_ENABLED=0
if [[ $(go env GOVERSION) != go1.26.12 ]]; then
    echo "HiProx Core 1.2.1 requires the verified Go 1.26.12 toolchain." >&2
    exit 2
fi

(
    cd "$root"
    node -e 'require("node:fs").writeFileSync(process.argv[1], require("./bundle.cjs")())' "$temp/app.html"
    cd core
    go test -json -mod=readonly -tags with_gvisor -run '^TestHiProx' ./component/dialer ./tunnel ./tunnel/statistic ./dns ./transport/anytls/session ./adapter/outbound |
        node -e '
            const fs=require("node:fs");
            const log=fs.readFileSync(0,"utf8").trim().split("\n").map(line=>JSON.parse(line));
            for(const event of log) if(event.Output) process.stdout.write(event.Output);
            const passed=log.filter(event=>event.Action==="pass" && event.Test?.startsWith("TestHiProx"));
            console.log("HiProx Core regression tests passed: "+passed.length);
            if(passed.length<10) process.exitCode=1;
        '
    go build -mod=readonly -trimpath -buildvcs=false -tags with_gvisor \
        -ldflags '-X github.com/metacubex/mihomo/constant.Version=HiProx-Core-1.2.1+Mihomo-1.19.33 -X github.com/metacubex/mihomo/constant.BuildTime=2026-12-17 -w -s -buildid=' \
        -o "$temp/hiprox-core" .
)
test "$(lipo -archs "$temp/hiprox-core")" = "$machine"
"$temp/hiprox-core" -v

app="$root/macos/App/bin/Release/net10.0-macos/$rid/HiProx.Mac.app"
dotnet build "$root/macos/App/HiProx.Mac.csproj" -c Release -r "$rid" \
    -p:HiProxView="$temp/app.html" -p:AppBundleDir="$app"
if [[ ! -d "$app" ]]; then
    echo "MSBuild did not produce $app" >&2
    find "$root/macos/App/bin/Release" -type d -name '*.app' -prune -print
    exit 1
fi
executable=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")
echo "Checking host $executable in $app"
test "$(lipo -archs "$app/Contents/MacOS/$executable")" = "$machine"
mkdir -p "$app/Contents/Helpers"
install -m 755 "$temp/hiprox-core" "$app/Contents/Helpers/hiprox-core"
codesign --force --sign - "$app/Contents/Helpers/hiprox-core"
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"

artifact="HiProx-macOS-phase1-$1.zip"
if [[ -e "$output/$artifact" || -e "$output/$artifact.sha256" ]]; then
    echo "Output already exists. Choose a new output directory." >&2
    exit 2
fi
ditto -c -k --keepParent "$app" "$output/$artifact"
(cd "$output" && shasum -a 256 "$artifact" > "$artifact.sha256")
