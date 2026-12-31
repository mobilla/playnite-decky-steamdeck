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

python3 - <<'PY'
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

# Playnite expects the extension files at the archive root.
source = Path("playnite-PlayniteDecky/bin/Release/net462")
with ZipFile("release/PlayniteDeckyExtension.pext", "w", ZIP_DEFLATED) as archive:
    for file in sorted(source.iterdir()):
        if file.suffix != ".pdb":
            archive.write(file, file.name)

PY
python3 .github/scripts/pack-decky.py
cp setup-windows.ps1 release/

echo
ls -l release
