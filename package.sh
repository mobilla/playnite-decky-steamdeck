#!/usr/bin/env bash
# Builds and tests both plugins, then writes installable packages to release/.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"

rm -rf release playnite-PlayniteDecky/bin/Release decky-PlayniteDecky/dist
mkdir release
python="${PACKAGE_PYTHON:-python3}"

(
  cd decky-PlayniteDecky
  pnpm install --frozen-lockfile
  pnpm run typecheck
  pnpm run test:frontend
  "$python" -m unittest discover -s tests
  pnpm run build
)
dotnet restore playnite-PlayniteDecky/PlayniteDeckyExtension.csproj --locked-mode
dotnet build playnite-PlayniteDecky/PlayniteDeckyExtension.csproj -c Release --no-restore

if [[ -n "${PLAYNITE_TOOLBOX:-}" ]]; then
  "$python" .github/scripts/pack-playnite.py
fi

"$python" - <<'PY'
import os
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

# Playnite expects the extension files at the archive root.
if not os.environ.get("PLAYNITE_TOOLBOX"):
    source = Path("playnite-PlayniteDecky/bin/Release/net462")
    with ZipFile("release/PlayniteDeckyExtension.pext", "w", ZIP_DEFLATED) as archive:
        for file in sorted(source.iterdir()):
            if file.suffix != ".pdb":
                archive.write(file, file.name)

# Decky expects a single top-level plugin folder.
source = Path("decky-PlayniteDecky")
files = [source / name for name in ("plugin.json", "package.json", "main.py", "dist/index.js")]
files += sorted((source / "backend").rglob("*.py"))
with ZipFile("release/playnite-decky.zip", "w", ZIP_DEFLATED) as archive:
    for file in files:
        # The plugin keeps its installed name, so saved profiles survive updates.
        archive.write(file, f"playnite-decky/{file.relative_to(source).as_posix()}")
PY
cp setup-windows.ps1 release/

echo
ls -l release
