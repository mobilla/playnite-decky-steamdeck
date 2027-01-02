from pathlib import Path
from shutil import copyfile
from subprocess import run
import sys
from tempfile import TemporaryDirectory
import unittest


class ReleaseMetadataTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(self.enterContext(TemporaryDirectory()))
        self.script = self.root / ".github/scripts/release-metadata.py"
        self.script.parent.mkdir(parents=True)
        copyfile(Path(__file__).with_name(self.script.name), self.script)
        self.changelog = self.root / "CHANGELOG.md"
        self.playnite = self.root / "playnite-PlayniteDecky/extension.yaml"
        self.decky = self.root / "decky-PlayniteDecky/package.json"
        self.notes = self.root / "release/release-notes.md"
        self.playnite.parent.mkdir()
        self.decky.parent.mkdir()
        self.changelog.write_text(
            "# Changelog\n\n## Unreleased\n\n- New feature.\n\n## 1.0.0\n\n- Initial release.\n",
            encoding="utf-8",
        )
        self.playnite.write_text("Id: keep-this\nVersion: 1.0.0\n", encoding="utf-8")
        self.decky.write_text('{"name":"keep-this","version":"1.0.0"}\n', encoding="utf-8")

    def command(self, *args, success=True):
        result = run([sys.executable, self.script, *args], capture_output=True, text=True)
        self.assertEqual(result.returncode == 0, success, result.stderr)
        return result

    def test_prepare_updates_both_manifests_and_preserves_past_notes(self):
        self.command("prepare", "1.1.0")
        self.command("check")
        self.assertEqual(self.playnite.read_text(), "Id: keep-this\nVersion: 1.1.0\n")
        self.assertIn('"version": "1.1.0"', self.decky.read_text())
        self.assertEqual(
            self.changelog.read_text(),
            "# Changelog\n\n## Unreleased\n\n## 1.1.0\n\n- New feature.\n\n## 1.0.0\n\n- Initial release.\n",
        )
        files = (self.changelog, self.playnite, self.decky)
        prepared = [file.read_bytes() for file in files]
        self.command("prepare", "1.1.0")
        self.assertEqual([file.read_bytes() for file in files], prepared)

    def test_rc_and_stable_use_the_same_notes(self):
        for tag in ("v1.0.0-rc1", "v1.0.0-rc.1", "v1.0.0"):
            self.command("notes", "--tag", tag, "--output", self.notes)
            self.assertEqual(self.notes.read_bytes(), b"- Initial release.\n")

    def test_invalid_tags_and_missing_notes_are_rejected(self):
        self.command("notes", "--tag", "v2.0.0", "--output", self.notes, success=False)
        self.command("notes", "--tag", "v1.0.0-rc0", "--output", self.notes, success=False)
        self.changelog.write_text("# Changelog\n\n## Unreleased\n\n## 1.0.0\n", encoding="utf-8")
        self.command("check", success=False)
        self.assertFalse(self.notes.exists())

    def test_partial_version_bump_can_be_prepared_again(self):
        self.decky.write_text('{"name":"keep-this","version":"1.1.0"}\n', encoding="utf-8")
        self.command("check", success=False)
        self.command("prepare", "1.1.0")
        self.command("check")

    def test_preparation_with_empty_unreleased_section_is_rejected(self):
        self.changelog.write_text("# Changelog\n\n## Unreleased\n\n## 1.0.0\n\n- Old notes.\n", encoding="utf-8")
        before = [file.read_bytes() for file in (self.playnite, self.decky, self.changelog)]
        self.command("prepare", "1.1.0", success=False)
        self.assertEqual([file.read_bytes() for file in (self.playnite, self.decky, self.changelog)], before)


if __name__ == "__main__":
    unittest.main()
