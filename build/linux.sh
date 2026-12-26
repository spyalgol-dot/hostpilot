#!/bin/sh
# Packages HostPilot for Linux: publish/HostPilot-linux-<x64|arm64>.tar.gz, with .NET and the Link mod inside.
# Run "gradlew jar" in link/ first.   build/linux.sh <x64|arm64> [version]
set -eu
arch=${1:-x64}
version=${2:-0.1.0}
cd "$(dirname "$0")/.."

ls link/build/libs/hostpilot-link-*.jar >/dev/null 2>&1 || { echo "No Link mod jar: run ./gradlew jar in link/ first." >&2; exit 1; }
out=publish/linux-$arch
if [ -e "$out" ]; then echo "$out is still there from last time. Delete it first." >&2; exit 1; fi
dotnet publish app/HostPilot.Linux/HostPilot.Linux.csproj -c Release -r "linux-$arch" --self-contained true \
  -p:PublishSingleFile=false -p:DebugType=None -p:DebugSymbols=false -p:Version="$version" -o "$out/hostpilot"
chmod 755 "$out/hostpilot/hostpilot"
tar -C "$out" --owner=0 --group=0 -czf "publish/HostPilot-linux-$arch.tar.gz" hostpilot
ls -l "publish/HostPilot-linux-$arch.tar.gz"
