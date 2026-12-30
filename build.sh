#!/usr/bin/env bash
# Builds everything into out/, then the installer. Works on Linux and in Git Bash on Windows.
# Needs: .NET 10 SDK, Node 22, Python 3 with pip, NSIS (makensis).
set -euo pipefail
cd "$(dirname "$0")"
SEARXNG=66aa12c6f5fa1a76d4be1918c6c1cd296f18a749
PY=$(command -v python3 || command -v python)
rm -rf out && mkdir -p out/app
(cd extension && npm ci --silent && npm run -s check && npm run -s build) &
"$PY" search/build.py out/search "$SEARXNG" &
for p in App Bridge; do dotnet publish "src/Clickloom.$p" -c Release -r win-x64 --self-contained -p:DebugType=none -o out/app -v quiet; done
for job in $(jobs -p); do wait "$job"; done
cp -r extension/dist/chrome out/app/extension-chrome
cp -r extension/dist/firefox out/app/extension-firefox
mv out/search out/app/search
cp installer/*.json installer/ADD-THE-EXTENSION.txt LICENSE THIRD-PARTY.txt out/app/
makensis -V2 installer/clickloom.nsi
ls -la out/Clickloom-Setup.exe
