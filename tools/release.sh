#!/usr/bin/env bash
# Builds the app and the installer locally, from WSL, for testing before a release:
#   tools/release.sh  ->  dist/SwAssistant-<version>-win-x64-setup.exe + .sha256
#   VERSION=0.1.0-test.2 tools/release.sh   builds as another version (testing updates; BUILDING.md)
# Real releases come from GitHub Actions (.github/workflows/release.yml): push a tag v<version>.
set -euo pipefail
cd "$(dirname "$0")/.."
version=${VERSION:-$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)}
dotnet=${DOTNET:-$(command -v dotnet || echo ~/.dotnet/dotnet)}
iscc=${ISCC:-"/mnt/c/Users/$(cmd.exe /c 'echo %USERNAME%' 2>/dev/null | tr -d '\r')/AppData/Local/Programs/Inno Setup 6/ISCC.exe"}
[ -x "$iscc" ] || iscc="/mnt/c/Program Files (x86)/Inno Setup 6/ISCC.exe"

echo "== SwAssistant $version"
rm -rf out dist
"$dotnet" build SwAssistant.sln -c Release -nologo -v quiet "-p:Version=$version"
# Nothing of Dassault's may ship: the interop types are embedded.
if ls out/app/SolidWorks.Interop.* out/app/addin/SolidWorks.Interop.* >/dev/null 2>&1; then echo "SolidWorks interop DLLs in the output"; exit 1; fi

win() { if command -v wslpath >/dev/null; then wslpath -w "$1"; else echo "$1"; fi; }
"$iscc" /Q "/DAppVersion=$version" "$(win installer/SwAssistant.iss)"
setup="dist/SwAssistant-$version-win-x64-setup.exe"
(cd dist && sha256sum "$(basename "$setup")" > "$(basename "$setup").sha256")
ls -la dist

