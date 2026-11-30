#!/usr/bin/env bash
# Builds the packages users download: one program file (and one archive) per system, with everything it needs inside.
#
#   scripts/publish.sh [linux-x64] [win-x64] [osx-arm64] ...      (default: linux-x64 and win-x64)
#
# The program (RemoteControl / RemoteControl.exe) holds .NET, the native libraries, pictures, sounds, fonts, language files and
# default options. Output: bin/<system>/ and publish/RemoteControl-<version>-<system>.{tar.gz,zip}.
set -euo pipefail
cd "$(dirname "$0")/.."
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props | head -1)
[ $# -gt 0 ] || set -- linux-x64 win-x64
for system in "$@"; do
    out=publish/$system
    rm -rf "$out"
    dotnet publish src/RemoteControl.App/RemoteControl.App.csproj -c Release -r "$system" --self-contained true \
        -p:DebugType=embedded -o "$out" --nologo -v:quiet
    mkdir -p "bin/$system" && cp "$out"/RemoteControl* "bin/$system/"
    name=RemoteControl-$version-$system
    case "$system" in
        win-*) (cd publish && rm -f "$name.zip" && if command -v zip >/dev/null; then cp -r "$system" "$name" && zip -qr "$name.zip" "$name" && rm -rf "$name"; fi) ;;
        *) tar -C publish --transform "s|^$system|$name|" -czf "publish/$name.tar.gz" "$system" ;;
    esac
    echo "$system: $(du -sh "bin/$system" | cut -f1) in bin/$system"
done
