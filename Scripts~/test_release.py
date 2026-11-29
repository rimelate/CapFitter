import io
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
import zipfile

import release

ROOT = Path(__file__).resolve().parents[1]


class ReleaseTests(unittest.TestCase):
    def test_package_excludes_generated_and_preserves_metadata(self):
        files = release.package_files(ROOT)
        self.assertIn("Editor/CapFitterNdmfPlugin.cs", files)
        self.assertIn("RimeRimeCapFitter.cs.meta", files)
        self.assertIn("Editor.meta", files)
        for name in files:
            self.assertNotIn(name.split("/")[0], ["Generated", "Generated.meta", ".git", ".github", ".claude", "Scripts~"])
            self.assertNotIn(Path(name).suffix, [".anim", ".controller", ".asset", ".prefab", ".fbx", ".png"])

    def test_unreviewed_file_is_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "Editor").mkdir()
            (root / "Editor/Avatar.asset").write_bytes(b"private mesh")
            with self.assertRaisesRegex(ValueError, "Unreviewed file"):
                release.package_files(root)

    def test_unreviewed_root_script_is_rejected(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "Editor").mkdir()
            (root / "Extra.cs").write_text("class Extra {}")
            with self.assertRaisesRegex(ValueError, "Unreviewed file"):
                release.package_files(root)

    def test_build_is_reproducible_and_zip_has_manifest_at_root(self):
        version = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))["version"]
        with tempfile.TemporaryDirectory() as folder:
            out = Path(folder)
            first = release.build(ROOT, out / "a", "v" + version)
            second = release.build(ROOT, out / "b", "v" + version)
            self.assertEqual(first.read_bytes(), second.read_bytes())
            with zipfile.ZipFile(first) as archive:
                self.assertIn("package.json", archive.namelist())
                self.assertEqual(set(archive.namelist()), set(release.package_files(ROOT)))

    def test_tag_mismatch_is_rejected(self):
        with self.assertRaises(ValueError):
            release.manifest_for(ROOT, "v999.0.0")

    def test_versions(self):
        for invalid in ["1.0", "01.0.0", "1.0.0-01", "1.0.0\n", "1.0.0+build"]:
            with self.assertRaises(ValueError):
                release.version_parts(invalid)

    def fixtures(self):
        downloads = {}
        releases = []
        for version, draft in [("1.3.4", False), ("1.4.0-beta.1", False), ("2.0.0", True)]:
            filename = release.ARCHIVE_PREFIX + version + ".zip"
            url = release.archive_url("v" + version, version)
            zip_url = "zip/" + version
            manifest = {"name": release.PACKAGE, "version": version, "url": url}
            downloads[zip_url] = self.make_zip(manifest)
            releases.append({"tag_name": "v" + version, "draft": draft, "prerelease": "-" in version,
                             "assets": [{"name": filename, "url": zip_url, "browser_download_url": url}]})
        return releases, downloads

    def make_zip(self, manifest):
        output = io.BytesIO()
        with zipfile.ZipFile(output, "w") as archive:
            archive.writestr("package.json", json.dumps(manifest))
        return output.getvalue()

    def test_listing_excludes_drafts_and_hashes_zip(self):
        releases, downloads = self.fixtures()
        index = release.collect_listing(releases, downloads.__getitem__)
        versions = index["packages"][release.PACKAGE]["versions"]
        self.assertEqual(set(versions), {"1.3.4", "1.4.0-beta.1"})
        self.assertEqual(versions["1.3.4"]["zipSHA256"], hashlib.sha256(downloads["zip/1.3.4"]).hexdigest())

    def test_partial_release_does_not_publish_broken_listing(self):
        releases, downloads = self.fixtures()
        releases[0]["assets"] = []
        with self.assertRaises(ValueError):
            release.collect_listing(releases, downloads.__getitem__)

    def test_prerelease_flag_must_match(self):
        releases, downloads = self.fixtures()
        releases[0]["prerelease"] = True
        with self.assertRaises(ValueError):
            release.collect_listing(releases, downloads.__getitem__)

    def test_zip_manifest_must_match_release_and_download(self):
        releases, downloads = self.fixtures()
        for changes in [{"name": "other.package"}, {"version": "9.0.0"}, {"url": "https://example.com/file.zip"}]:
            with self.subTest(changes=changes):
                manifest = {"name": release.PACKAGE, "version": "1.3.4", "url": release.archive_url("v1.3.4", "1.3.4")}
                manifest.update(changes)
                downloads["zip/1.3.4"] = self.make_zip(manifest)
                with self.assertRaises(ValueError):
                    release.collect_listing(releases, downloads.__getitem__)


if __name__ == "__main__":
    unittest.main()
