from argparse import ArgumentParser
import json
from pathlib import Path
import re
from zipfile import ZIP_DEFLATED, ZipFile

# Preserve the installed folder name so saved Deck profiles survive an update.
source = Path("decky-PlayniteDecky")
parser = ArgumentParser()
parser.add_argument("--tag")
args = parser.parse_args()
if args.tag:
    tag = re.fullmatch(r"v([0-9]+\.[0-9]+\.[0-9]+)(?:-rc[1-9][0-9]*)?", args.tag)
    version = json.loads((source / "package.json").read_text(encoding="utf-8"))["version"]
    if not tag or version != tag[1]:
        parser.error(f"Decky package version {version} does not match tag {args.tag}")

files = [source / name for name in ("plugin.json", "package.json", "main.py", "dist/index.js")]
files += sorted((source / "backend").rglob("*.py"))
with ZipFile("release/playnite-decky.zip", "w", ZIP_DEFLATED) as archive:
    for file in files:
        archive.write(file, f"playnite-decky/{file.relative_to(source).as_posix()}")
