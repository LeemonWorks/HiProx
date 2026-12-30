#!/bin/bash
# Executed by the approved administrator prompt from a root-owned staging directory.
set -euo pipefail
export PATH=/usr/bin:/bin:/usr/sbin:/sbin

label=com.leemonworks.hiprox.tun
tool_dir=/Library/PrivilegedHelperTools
plist_dir=/Library/LaunchDaemons
tool="$tool_dir/$label"
plist="$plist_dir/$label.plist"
proxy_lease="$tool.proxy.plist"

[[ $EUID == 0 ]]
# Reject redirected or writable installation locations before changing either file.
for directory in "$tool_dir" "$plist_dir"; do
    if [[ $directory == "$tool_dir" && ! -e $directory && ! -L $directory ]]; then continue; fi
    [[ ! -L $directory && $(stat -f %Su "$directory") == root ]]
    mode=$(stat -f %Lp "$directory")
    (( (8#$mode & 022) == 0 ))
done
restore_owned_proxy() {
    # The current helper wrote this lease. Recover it before replacing that helper.
    if [[ -e $proxy_lease || -L $proxy_lease ]]; then
        [[ -f $tool && ! -L $tool && $(stat -f %Su "$tool") == root ]] || return 1
        mode=$(stat -f %Lp "$tool") || return 1
        (( (8#$mode & 022) == 0 )) || return 1
        "$tool" --proxy-recover-owned
    fi
}

if [[ ${1:-} == remove && $# == 1 ]]; then
    loaded=0
    if launchctl print "system/$label" >/dev/null 2>&1; then
        launchctl bootout "system/$label"
        loaded=1
    fi
    if ! restore_owned_proxy; then
        if ((loaded)); then launchctl bootstrap system "$plist"; fi
        exit 1
    fi
    rm -f -- "$plist" "$tool"
    exit
fi

[[ $# == 2 && $1 =~ ^[1-9][0-9]{0,8}$ && $2 =~ ^[a-f0-9]{40}$ ]]
approved_uid=$1
approved_core=$2
stage=$(cd "$(dirname "$0")" && pwd -P)
[[ $stage == /private/var/tmp/hiprox.* && -f $stage/service ]]
if [[ ! -e $tool_dir ]]; then install -d -o root -g wheel -m 755 "$tool_dir"; fi
for file in "$tool" "$plist"; do
    [[ ! -L $file ]]
    if [[ -e $file ]]; then
        [[ -f $file && $(stat -f %Su "$file") == root ]]
        cp -p "$file" "$stage/${file##*/}.previous"
    fi
done

new_tool=$(mktemp "$tool_dir/.$label.XXXXXXXX")
new_plist=$(mktemp "$plist_dir/.$label.XXXXXXXX")
if launchctl print "system/$label" >/dev/null 2>&1; then
    old_loaded=1
else
    old_loaded=0
fi
replace_started=0
installed=0
cleanup() {
    local result=$?
    trap - EXIT
    if ((replace_started && !installed)); then
        if launchctl print "system/$label" >/dev/null 2>&1; then
            launchctl bootout "system/$label" || result=1
        fi
        for file in "$tool" "$plist"; do
            if [[ -f $stage/${file##*/}.previous ]]; then
                mv -f -- "$stage/${file##*/}.previous" "$file" || result=1
            else
                rm -f -- "$file" || result=1
            fi
        done
        if ((old_loaded)); then
            launchctl bootstrap system "$plist" || result=1
        fi
    fi
    rm -f -- "$new_tool" "$new_plist"
    exit "$result"
}
trap cleanup EXIT

install -o root -g wheel -m 755 "$stage/service" "$new_tool"
cat > "$new_plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>$label</string>
  <key>ProgramArguments</key>
  <array><string>$tool</string><string>--broker-serve</string><string>$approved_uid</string><string>$approved_core</string></array>
  <key>ThrottleInterval</key><integer>1</integer>
  <key>AssociatedBundleIdentifiers</key><array><string>com.leemonworks.hiprox.macos.phase1</string></array>
  <key>Sockets</key>
  <dict><key>TUN</key><dict>
    <key>SockPathName</key><string>/var/run/$label.sock</string>
    <key>SockPathMode</key><integer>438</integer>
  </dict></dict>
</dict>
</plist>
EOF
chown root:wheel "$new_plist"
chmod 644 "$new_plist"
plutil -lint "$new_plist"
if ((old_loaded)); then
    launchctl bootout "system/$label"
fi
replace_started=1
restore_owned_proxy
mv -f -- "$new_tool" "$tool"
mv -f -- "$new_plist" "$plist"
launchctl bootstrap system "$plist"
installed=1
