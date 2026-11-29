"""Build audited VPM archives and the VPM listing. Python 3.10+, standard library only."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import re
import urllib.request
import zipfile

PACKAGE = "io.github.rimelate.capfitter"
REPOSITORY = "rimelate/CapFitter"
ARCHIVE_PREFIX = "CapFitter_v"
GITHUB = "https://github.com/" + REPOSITORY
LISTING = "https://raw.githubusercontent.com/" + REPOSITORY + "/vpm/index.json"
# Only reviewed source files can enter a package. Generated animations, controllers,
# avatar meshes and local settings are never distributed.
CODE_EXTENSIONS = {".cs", ".asmdef"}
ROOT_FILES = {
    "package.json", "README.md", "CHANGELOG.md", "LICENSE.md", "CapFitter-Guide.md",
    "RimeRime.CapFitter.asmdef", "RimeRimeCapFitter.cs", "RimeRimeFitterCommon.cs",
    "RimeRimeHoodieFitter.cs",
}
# Migration may only remove code and the guide; never Generated.
LEGACY_FOLDERS = {r"Assets\rimerime\capfitter\Editor"}
LEGACY_FILES = {
    r"Assets\rimerime\capfitter\RimeRime.CapFitter.asmdef",
    r"Assets\rimerime\capfitter\RimeRimeCapFitter.cs",
    r"Assets\rimerime\capfitter\RimeRimeFitterCommon.cs",
    r"Assets\rimerime\capfitter\RimeRimeHoodieFitter.cs",
    r"Assets\rimerime\capfitter\CapFitter-Guide.md",
}
VERSION = re.compile(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?")


def version_parts(value):
    match = VERSION.fullmatch(value)
    if not match:
        raise ValueError("Use a SemVer version without build metadata: " + value)
    if match[4] and any(p.isdigit() and len(p) > 1 and p[0] == "0" for p in match[4].split(".")):
        raise ValueError("Invalid prerelease identifier")
    return tuple(int(match[i]) for i in (1, 2, 3)), match[4]


def archive_url(tag, version):
    return GITHUB + "/releases/download/" + tag + "/" + ARCHIVE_PREFIX + version + ".zip"


def manifest_for(root, tag):
    manifest = json.loads((root / "package.json").read_text(encoding="utf-8-sig"))
    version_parts(manifest["version"])
    if manifest["name"] != PACKAGE or tag != "v" + manifest["version"]:
        raise ValueError("Release tag must match package.json: v" + manifest["version"])
    if manifest["url"] != archive_url(tag, manifest["version"]):
        raise ValueError("Update package.json url to match the release tag")
    if set(manifest.get("legacyFolders", {})) != LEGACY_FOLDERS:
        raise ValueError("legacyFolders must only contain the Editor code folder")
    if set(manifest.get("legacyFiles", {})) != LEGACY_FILES:
        raise ValueError("legacyFiles must only contain the root code files and the guide")
    return manifest


def package_files(root):
    selected = set(ROOT_FILES)
    # A new root script must be added to ROOT_FILES on purpose.
    for path in root.iterdir():
        if path.is_file() and path.suffix in CODE_EXTENSIONS and path.name not in ROOT_FILES:
            raise ValueError("Unreviewed file in distribution source: " + path.name)
    for path in (root / "Editor").rglob("*"):
        if path.is_symlink():
            raise ValueError("Symlinks are not allowed: " + str(path))
        if not path.is_file() or path.suffix == ".meta":
            continue
        rel = path.relative_to(root).as_posix()
        if path.parent != root / "Editor" or path.suffix not in CODE_EXTENSIONS:
            raise ValueError("Unreviewed file in distribution source: " + rel)
        selected.add(rel)
    for name in list(selected):
        source = root / name
        if not source.is_file() or source.is_symlink():
            raise ValueError("Missing or unsafe source: " + name)
        meta = root / (name + ".meta")
        if not meta.is_file():
            # Stable GUIDs keep scene references and VPM migration working.
            raise ValueError("Missing file metadata: " + name)
        selected.add(name + ".meta")
        parent = source.parent
        while parent != root:
            folder_meta = parent.with_name(parent.name + ".meta")
            if not folder_meta.is_file():
                raise ValueError("Missing folder metadata: " + str(folder_meta))
            selected.add(folder_meta.relative_to(root).as_posix())
            parent = parent.parent
    return sorted(selected)


def build(root, output, tag):
    manifest = manifest_for(root, tag)
    files = package_files(root)
    output.mkdir(parents=True, exist_ok=True)
    archive = output / (ARCHIVE_PREFIX + manifest["version"] + ".zip")
    with zipfile.ZipFile(archive, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zipped:
        for name in files:
            info = zipfile.ZipInfo(name, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o100644 << 16
            zipped.writestr(info, (root / name).read_bytes())
    write_json(output / "package.json", manifest)
    audit = {"archive": archive.name, "sha256": hashlib.sha256(archive.read_bytes()).hexdigest(), "files": files}
    write_json(output / "package-audit.json", audit)
    print("Built", archive.name, "with", len(files), "reviewed files")
    return archive


def write_json(path, value):
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def request(url, binary=False):
    # Credentials are only sent to the GitHub API, never to release redirects.
    if not url.startswith("https://api.github.com/repos/" + REPOSITORY + "/"):
        raise ValueError("Unexpected API URL")
    headers = {"Accept": "application/octet-stream" if binary else "application/vnd.github+json",
               "User-Agent": "CapFitter-release"}
    token = os.environ.get("GH_TOKEN")
    if token:
        headers["Authorization"] = "Bearer " + token

    class Redirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self, req, fp, code, msg, headers, newurl):
            if not newurl.startswith("https://"):
                raise ValueError("Non-HTTPS release redirect")
            redirected = super().redirect_request(req, fp, code, msg, headers, newurl)
            redirected.remove_header("Authorization")
            return redirected

    opener = urllib.request.build_opener(Redirect())
    with opener.open(urllib.request.Request(url, headers=headers), timeout=60) as response:
        data = response.read()
    return data if binary else json.loads(data)


def collect_listing(releases, download):
    versions = {}
    for release in releases:
        if release["draft"]:
            continue
        tag = release["tag_name"]
        if not tag.startswith("v"):
            continue
        version = tag[1:]
        _, prerelease = version_parts(version)
        assets = {asset["name"]: asset for asset in release.get("assets", [])}
        filename = ARCHIVE_PREFIX + version + ".zip"
        expected = archive_url(tag, version)
        if filename not in assets or assets[filename]["browser_download_url"] != expected:
            raise ValueError("Package archive missing or URL mismatch for " + version)
        data = download(assets[filename]["url"])
        # Read the package manifest directly from the archive. Release assets only need the ZIP.
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            if archive.namelist().count("package.json") != 1 or archive.getinfo("package.json").file_size > 65536:
                raise ValueError("Missing, duplicate or oversized package manifest")
            manifest = json.loads(archive.read("package.json").decode("utf-8-sig"))
        if manifest.get("name") != PACKAGE or manifest.get("version") != version:
            raise ValueError("Tag/package manifest mismatch for " + tag)
        if manifest.get("url") != expected:
            raise ValueError("Manifest download URL mismatch for " + tag)
        if bool(release["prerelease"]) != bool(prerelease):
            raise ValueError("GitHub prerelease flag must agree with the SemVer version")
        manifest["zipSHA256"] = hashlib.sha256(data).hexdigest()
        versions[version] = manifest
    return {"name": "CapFitter / HoodieFitter", "id": PACKAGE + ".repository", "url": LISTING,
            "author": "rimelate", "packages": {PACKAGE: {"versions": versions}}}


def listing(output):
    releases = []
    page = 1
    while True:
        batch = request("https://api.github.com/repos/" + REPOSITORY + "/releases?per_page=100&page=" + str(page))
        releases.extend(batch)
        if len(batch) < 100:
            break
        page += 1
    index = collect_listing(releases, lambda url: request(url, binary=True))
    output.mkdir(parents=True, exist_ok=True)
    write_json(output / "index.json", index)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["build", "listing"])
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--tag")
    args = parser.parse_args()
    if args.command == "build":
        if not args.tag:
            parser.error("build requires --tag")
        build(args.root.resolve(), args.output, args.tag)
    else:
        listing(args.output)
