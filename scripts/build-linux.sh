#!/bin/sh
# Builds the Linux port (linux/) as self-contained tarballs for x64 and arm64:
#   build/JBLControl-linux-<arch>-<version>.tar.gz and build/JBLControl-linux-<version>.sha256
# Each unpacks to a folder with install.sh, which installs for the current user.
set -eu
export AVALONIA_TELEMETRY_OPTOUT=1 # Avalonia's build tooling otherwise reports anonymous build stats
root=$(cd "$(dirname "$0")/.." && pwd)
cd "$root"
version=$(sed -n '/CFBundleShortVersionString/{n;s/.*<string>\(.*\)<\/string>.*/\1/p;}' Resources/Info.plist)
mkdir -p build
rm -f build/JBLControl-linux-*.tar.gz "build/JBLControl-linux-$version.sha256"
for arch in x64 arm64; do
  name=JBLControl-linux-$arch-$version
  stage=build/linux-stage/$name
  rm -rf "$stage"
  mkdir -p "$stage"
  dotnet publish linux/JBLControl.Linux/JBLControl.Linux.csproj -c Release -r "linux-$arch" --self-contained \
    -p:DebugType=none -o "$stage/app"
  cp linux/packaging/install.sh linux/packaging/uninstall.sh linux/packaging/io.github.ffrafat.JBLControl.desktop "$stage/"
  chmod +x "$stage/install.sh" "$stage/uninstall.sh" "$stage/app/jblcontrol"
  tar -C build/linux-stage -czf "build/$name.tar.gz" "$name"
done
(cd build && sha256sum JBLControl-linux-*-"$version".tar.gz > "JBLControl-linux-$version.sha256")
cat "build/JBLControl-linux-$version.sha256"
