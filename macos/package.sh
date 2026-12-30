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
trap 'rm -rf -- "$temp"' EXIT
export GOTOOLCHAIN=local GOWORK=off GOFLAGS=
export GOOS=darwin GOARCH="$goarch" CGO_ENABLED=0
if [[ $(go env GOVERSION) != go1.26.12 ]]; then
    echo "HiProx Core 1.2.2 requires the verified Go 1.26.12 toolchain." >&2
    exit 2
fi

plist="$root/macos/App/Info.plist"
version=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$plist")
build=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$plist")
artifact="HiProx-macOS-$version-build$build-$1.dmg"
if [[ -e "$output/$artifact" || -e "$output/$artifact.sha256" ]]; then
    echo "Output already exists. Choose a new output directory." >&2
    exit 2
fi

# Use the same pinned Country.mmdb input as the 5.1.2 desktop build.
curl --fail --silent --show-error --location --retry 6 --retry-all-errors --connect-timeout 15 --max-time 120 --retry-max-time 240 -o "$temp/inputs.zip" \
    https://github.com/LeemonWorks/HiProx/releases/download/v4.1.0/HiProx-4.1.0-inputs.zip
echo "07060a5639fa319a44151181ae3c84cb82c25b2bf1f93080555a0931838b4fd1  $temp/inputs.zip" | shasum -a 256 -c -

(
    cd "$root"
    node macos/bundle.cjs "$temp/app.html" "$machine"
)
app="$root/macos/App/bin/Release/net10.0-macos/$rid/HiProx.Mac.app"
dotnet build "$root/macos/App/HiProx.Mac.csproj" -c Release -r "$rid" -p:HiProxView="$temp/app.html"
if [[ ! -d "$app" ]]; then
    echo "MSBuild did not produce $app" >&2
    find "$root/macos/App/bin/Release" -type d -name '*.app' -prune -print
    exit 1
fi
executable=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleExecutable' "$app/Contents/Info.plist")
echo "Checking host $executable in $app"
test "$(lipo -archs "$app/Contents/MacOS/$executable")" = "$machine"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$app/Contents/Info.plist")" = "$version"
test "$(/usr/libexec/PlistBuddy -c 'Print :CFBundleVersion' "$app/Contents/Info.plist")" = "$build"

(
    cd "$root"
    cd core
    go test -json -mod=readonly -tags with_gvisor -run '^TestHiProx' ./component/dialer ./tunnel ./tunnel/statistic ./dns ./transport/anytls/session ./adapter/outbound |
        node -e '
            const fs=require("node:fs");
            const log=fs.readFileSync(0,"utf8").trim().split("\n").map(line=>JSON.parse(line));
            for(const event of log) if(event.Output) process.stdout.write(event.Output);
            const passed=log.filter(event=>event.Action==="pass" && event.Test?.startsWith("TestHiProx"));
            console.log("HiProx Core regression tests passed: "+passed.length);
            if(passed.length<11) process.exitCode=1;
        '
    go build -mod=readonly -trimpath -buildvcs=false -tags with_gvisor,hiprox_macos \
        -ldflags '-X github.com/metacubex/mihomo/constant.Version=HiProx-Core-1.2.2+Mihomo-1.19.33 -X github.com/metacubex/mihomo/constant.BuildTime=2026-12-22 -w -s -buildid=' \
        -o "$temp/hiprox-core" .
)
test "$(lipo -archs "$temp/hiprox-core")" = "$machine"
"$temp/hiprox-core" -v

unzip -p "$temp/inputs.zip" vendor/Country.mmdb > "$app/Contents/Resources/Country.mmdb"
test -s "$app/Contents/Resources/Country.mmdb"
icons="$temp/HiProx.iconset"
mkdir "$icons"
for size in 16 32 128 256 512; do
    cp "$root/brand/$size.png" "$icons/icon_${size}x${size}.png"
    cp "$root/brand/$((size * 2)).png" "$icons/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$icons" -o "$app/Contents/Resources/HiProx.icns"
mkdir -p "$app/Contents/Helpers"
install -m 755 "$temp/hiprox-core" "$app/Contents/Helpers/hiprox-core"
broker_build=$(uuidgen)
xcrun clang -arch "$machine" -mmacosx-version-min=15.0 -Wall -Werror -O2 -fobjc-arc -c \
    "$root/macos/Native/proxy-service.m" -o "$temp/hiprox-proxy.o"
xcrun clang -arch "$machine" -mmacosx-version-min=15.0 -Wall -Werror -O2 \
    -DHIPROX_TUN_BROKER "-DHIPROX_TUN_BUILD_ID=\"$broker_build\"" \
    "$root/macos/Native/tun-service.c" "$root/macos/Native/tun-broker.c" \
    "$temp/hiprox-proxy.o" -framework CoreFoundation -framework Foundation -framework Security \
    -framework SystemConfiguration -o "$app/Contents/Helpers/hiprox-tun"
install -m 644 "$root/macos/Native/tun-install.sh" "$app/Contents/Resources/install-tun-service.sh"
codesign --force --options runtime --sign - "$app/Contents/Helpers/hiprox-tun"
codesign --force --sign - "$app/Contents/Helpers/hiprox-core"
codesign --force --sign - "$app"
codesign --verify --deep --strict "$app"
"$app/Contents/Helpers/hiprox-tun" --broker-validate-build
"$app/Contents/Helpers/hiprox-tun" --broker-proxy-validate

image="$temp/image"
mkdir "$image"
ditto "$app" "$image/HiProx.app"
ln -s /Applications "$image/Applications"
cp "$root/macos/打不开？打开隐私与安全性.webloc" "$image/"
cp "$root/macos/安装与使用说明.txt" "$image/安装与使用说明.txt"
# DiskImages can briefly report EBUSY while the host indexes the staging tree.
for attempt in 1 2 3; do
    candidate="$temp/HiProx-$attempt.dmg"
    if LC_MESSAGES=C hdiutil create -srcfolder "$image" -volname "将 HiProx 拖到 Applications" -fs HFS+ -format UDZO "$candidate" 2>"$temp/image.err"; then
        hdiutil verify "$candidate"
        mv "$candidate" "$output/$artifact"
        break
    fi
    cat "$temp/image.err" >&2
    if ((attempt == 3)) || ! grep -Fq 'Resource busy' "$temp/image.err"; then exit 1; fi
    sleep $((attempt * 10))
done
(cd "$output" && shasum -a 256 "$artifact" > "$artifact.sha256")
