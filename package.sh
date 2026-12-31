#!/usr/bin/env bash
# Builds and tests both plugins, then writes installable packages to release/.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

rm -rf release playnite-PlayniteDecky/bin/Release decky-PlayniteDecky/dist
mkdir release

(
  cd decky-PlayniteDecky
  pnpm install --frozen-lockfile
  pnpm run typecheck
  pnpm run test
  pnpm run build
)
dotnet restore playnite-PlayniteDecky/PlayniteDeckyExtension.csproj --locked-mode
dotnet build playnite-PlayniteDecky/PlayniteDeckyExtension.csproj -c Release --no-restore

if command -v python3 >/dev/null && python3 -c '' 2>/dev/null; then
  python=python3
else
  python=python
fi
"$python" - <<'PY'
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

# Playnite expects the extension files at the archive root.
source = Path("playnite-PlayniteDecky/bin/Release/net462")
with ZipFile("release/PlayniteDeckyExtension.pext", "w", ZIP_DEFLATED) as archive:
    for name in ("extension.yaml", "PlayniteDeckyExtension.dll", "setup-windows.ps1"):
        archive.write(source / name, name)

PY
"$python" .github/scripts/pack-decky.py
cp setup-windows.ps1 release/

echo
ls -l release
