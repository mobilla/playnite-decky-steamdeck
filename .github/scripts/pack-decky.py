from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile

# Preserve the installed folder name so saved Deck profiles survive an update.
source = Path("decky-PlayniteDecky")
files = [source / name for name in ("plugin.json", "package.json", "main.py", "dist/index.js")]
files += sorted((source / "backend").rglob("*.py"))
with ZipFile("release/playnite-decky.zip", "w", ZIP_DEFLATED) as archive:
    for file in files:
        archive.write(file, f"playnite-decky/{file.relative_to(source).as_posix()}")
