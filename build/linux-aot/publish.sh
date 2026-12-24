#!/bin/sh
# Runs inside the build container: publish.sh <runtime> <configuration> <framework>. See publish-linux.ps1.
set -eu

# Works on a copy, so the container leaves no files of its own in the repository's bin and obj folders.
mkdir /work
cd /repo
tar --exclude=bin --exclude=obj -cf - src "build/xmpp-native/$1" | tar -xf - -C /work
cd /work
# AOT_ARGS comes from the image and is meant to split into separate arguments.
dotnet publish src/Hisa.App/Hisa.App.csproj -c "$2" -f "$3" -r "$1" --self-contained true \
    -p:PublishAot=true -p:RequireXmppNative=true -p:DebugType=none -p:DebugSymbols=false $AOT_ARGS -o /out
chown -R "$(stat -c %u:%g /out)" /out
