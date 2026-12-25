#!/usr/bin/env bash
# Builds and tests both plugins, then writes installable packages to release/.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

rm -rf release PlayniteDeckyExtension/bin/Release playnite-decky/dist
mkdir release

(
  cd playnite-decky
  pnpm install --frozen-lockfile
  pnpm run typecheck
  pnpm run test
  pnpm run build
)
dotnet build PlayniteDeckyExtension/PlayniteDeckyExtension.csproj -c Release

python3 - <<'PY'
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

# Playnite expects the extension files at the archive root.
source = Path("PlayniteDeckyExtension/bin/Release/net462")
with ZipFile("release/PlayniteDeckyExtension.pext", "w", ZIP_DEFLATED) as archive:
    for file in sorted(source.iterdir()):
        if file.suffix != ".pdb":
            archive.write(file, file.name)

# Decky expects a single top-level plugin folder.
source = Path("playnite-decky")
files = [source / name for name in ("plugin.json", "package.json", "main.py", "dist/index.js")]
files += sorted((source / "backend").rglob("*.py"))
with ZipFile("release/playnite-decky.zip", "w", ZIP_DEFLATED) as archive:
    for file in files:
        archive.write(file, file.as_posix())
PY
cp setup-windows.ps1 release/

echo
ls -l release
