import os
import shutil
import subprocess
from pathlib import Path
from tempfile import TemporaryDirectory

toolbox = Path(os.environ["PLAYNITE_TOOLBOX"])
release = Path("release").resolve()
output = Path("playnite-PlayniteDecky/bin/Release/net462")

with TemporaryDirectory() as temporary:
    stage = Path(temporary)
    for name in ("PlayniteDeckyExtension.dll", "extension.yaml", "setup-windows.ps1"):
        shutil.copyfile(output / name, stage / name)
    subprocess.run([toolbox, "pack", stage, release], cwd=toolbox.parent, check=True)

packages = list(release.glob("*.pext"))
if len(packages) != 1:
    raise SystemExit(f"Toolbox produced {len(packages)} extension packages, expected one.")
packages[0].replace(release / "PlayniteDeckyExtension.pext")
