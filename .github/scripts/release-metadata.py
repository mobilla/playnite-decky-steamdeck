"""Prepare the next release and read the notes for a Git tag."""

from argparse import ArgumentParser
import json
from pathlib import Path
import re
from shutil import copymode
from tempfile import NamedTemporaryFile

ROOT = Path(__file__).resolve().parents[2]
CHANGELOG = ROOT / "CHANGELOG.md"
PLAYNITE = ROOT / "playnite-PlayniteDecky/extension.yaml"
DECKY = ROOT / "decky-PlayniteDecky/package.json"
NUMBER = r"(?:0|[1-9][0-9]*)"
VERSION = rf"{NUMBER}\.{NUMBER}\.{NUMBER}"
TAG = re.compile(rf"v({VERSION})(?:-rc\.?[1-9][0-9]*)?")
HEADING = re.compile(rf"^## (Unreleased|{VERSION})[ \t]*$", re.MULTILINE)
MANIFEST_VERSION = re.compile(rf"^Version:[ \t]*({VERSION})[ \t]*$", re.MULTILINE)


def read_sections(changelog):
    headings = list(HEADING.finditer(changelog))
    if not headings or headings[0][1] != "Unreleased":
        raise ValueError("CHANGELOG.md must start with an Unreleased section.")
    if len({heading[1] for heading in headings}) != len(headings):
        raise ValueError("CHANGELOG.md has duplicate release headings.")
    return {
        heading[1]: (heading.end(), headings[index + 1].start() if index + 1 < len(headings) else len(changelog))
        for index, heading in enumerate(headings)
    }


def check(version, playnite_version, decky_version, changelog, sections):
    if playnite_version != version or decky_version != version:
        raise ValueError(
            f"Expected version {version}, found Playnite {playnite_version} and Decky {decky_version}."
        )
    start, end = sections.get(version, (0, 0))
    notes = changelog[start:end].strip()
    if not notes:
        raise ValueError(f"CHANGELOG.md needs release notes for {version}.")
    return notes


def write_file(path, content):
    with NamedTemporaryFile(mode="w", encoding="utf-8", newline="\n", dir=path.parent, delete=False) as output:
        staged = Path(output.name)
    try:
        staged.write_text(content, encoding="utf-8", newline="\n")
        if path.exists():
            copymode(path, staged)
        staged.replace(path)
    finally:
        staged.unlink(missing_ok=True)


def prepare(version, manifest, manifest_version, package, changelog, sections):
    if not re.fullmatch(VERSION, version):
        raise ValueError("Use a three-part version such as 1.1.0.")
    previous = next((section for section in sections if section != "Unreleased"), None)
    if previous is None:
        raise ValueError("CHANGELOG.md needs the current release section.")
    if version == previous:
        check(version, manifest_version[1], package["version"], changelog, sections)
        return
    if version in sections or tuple(map(int, version.split("."))) <= tuple(map(int, previous.split("."))):
        raise ValueError(f"The next release version must be newer than {previous}.")
    if {manifest_version[1], package["version"]} - {previous, version}:
        raise ValueError("The package versions do not match the current or next changelog version.")

    start, end = sections["Unreleased"]
    notes = changelog[start:end].strip()
    if not notes:
        raise ValueError("Add release notes under ## Unreleased before preparing a release.")

    updated_manifest = manifest[:manifest_version.start(1)] + version + manifest[manifest_version.end(1):]
    package["version"] = version
    updated_package = json.dumps(package, indent=2, ensure_ascii=False) + "\n"
    updated_changelog = f"{changelog[:start]}\n\n## {version}\n\n{notes}\n\n{changelog[end:]}"
    # Write the changelog last so another prepare run can finish a partial version bump.
    write_file(PLAYNITE, updated_manifest)
    write_file(DECKY, updated_package)
    write_file(CHANGELOG, updated_changelog)


def main():
    parser = ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("prepare", help="Move Unreleased notes to a new version and update both manifests.").add_argument("version")
    commands.add_parser("check", help="Verify that current package versions and release notes match.")
    notes = commands.add_parser("notes", help="Validate a release tag and write its changelog notes.")
    notes.add_argument("--tag", required=True)
    notes.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()

    try:
        manifest = PLAYNITE.read_text(encoding="utf-8")
        manifest_versions = list(MANIFEST_VERSION.finditer(manifest))
        if len(manifest_versions) != 1:
            raise ValueError("extension.yaml must have exactly one three-part Version.")
        manifest_version = manifest_versions[0]
        package = json.loads(DECKY.read_text(encoding="utf-8"))
        decky_version = package.get("version") if isinstance(package, dict) else None
        if not isinstance(decky_version, str) or not re.fullmatch(VERSION, decky_version):
            raise ValueError("Decky package.json must have a three-part version.")
        changelog = CHANGELOG.read_text(encoding="utf-8")
        sections = read_sections(changelog)
        if args.command == "prepare":
            prepare(args.version, manifest, manifest_version, package, changelog, sections)
            print(f"Prepared {args.version}. After merging, tag v{args.version}-rc1 or v{args.version}.")
        elif args.command == "check":
            check(manifest_version[1], manifest_version[1], decky_version, changelog, sections)
        else:
            tag = TAG.fullmatch(args.tag)
            if not tag:
                raise ValueError("Use vX.Y.Z or vX.Y.Z-rcN for a release tag.")
            body = check(tag[1], manifest_version[1], decky_version, changelog, sections)
            args.output.parent.mkdir(parents=True, exist_ok=True)
            write_file(args.output, body + "\n")
    except (OSError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
