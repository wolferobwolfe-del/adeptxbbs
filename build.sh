#!/bin/bash
# AdeptXBBS for Windows - release build (Linux build host: .NET SDK + Mono 4.8 reference assemblies + Wine/Inno Setup)
# Produces dist/win-x86, dist/win-x64 and the two Inno Setup installers.
set -e
cd "$(dirname "$0")"
python3 tools/genlang.py
for ARCH in x86 x64; do
  echo "=== Building win-$ARCH"
  rm -rf src/AdeptX.Core/obj src/AdeptX/obj src/AdeptNL/obj "dist/win-$ARCH"
  for P in AdeptX AdeptNL; do
    dotnet build "src/$P/$P.csproj" -c Release -p:Platform=$ARCH -p:PlatformTarget=$ARCH \
      -p:RestoreConfigFile="$PWD/tools/nuget-offline.config" -o "dist/win-$ARCH" -nologo -v q | grep -E "error|Warn|Build succeeded" || true
  done
  rm -f dist/win-$ARCH/*.pdb dist/win-$ARCH/*.deps.json
  file dist/win-$ARCH/*.exe dist/win-$ARCH/*.dll
done
rm -rf src/AdeptX.Core/obj src/AdeptX/obj src/AdeptNL/obj
if [ -x "$(command -v wine)" ] && [ -f "${ISCC:-$HOME/innosetup/ISCC.exe}" ]; then
  for ARCH in x86 x64; do
    (cd installer && WINEDEBUG=-all WINEPREFIX="${WINEPREFIX:-/root/.wine}" wine "${ISCC:-$HOME/innosetup/ISCC.exe}" /Q /DARCH=$ARCH AdeptXBBS.iss)
  done
fi
ls -la dist
