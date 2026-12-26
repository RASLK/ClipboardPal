"""Stage, verify and publish one GitHub Release from prebuilt packages."""

import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import quote

from packages import checksum_digest, package_files, stable_tags, verify_packages, verify_release_tag


NOTES = """- Windows x64/x86: MSI installer or portable ZIP.
- macOS Apple Silicon/Intel: DMG with an ad hoc signature; no notarization.
- Linux x64: AppImage or portable ZIP.

Each package has a matching `.sha256sum` file.
Verify it with `sha256sum -c <package>.sha256sum` (or `shasum -a 256 -c` on macOS).
"""

MARKER_PREFIX = "<!-- clipboardpal-release:"


class GitHub:
    def __init__(self, repository):
        self.releases = f"repos/{repository}/releases"

    def api(self, *args):
        return subprocess.check_output(["gh", "api", *args])

    def list_releases(self):
        pages = json.loads(self.api("--paginate", "--slurp", self.releases + "?per_page=100"))
        return [release for page in pages for release in page]

    def find_release(self, tag):
        matches = [release for release in self.list_releases() if release["tag_name"] == tag]
        if len(matches) > 1:
            raise ValueError(f"Multiple GitHub releases exist for {tag}")
        return matches[0] if matches else None

    def verify_tag(self, tag, commit):
        # The peeled ref is present for annotated tags; the raw ref is the commit for lightweight tags.
        lines = subprocess.check_output(["git", "ls-remote", "--tags", "origin"], text=True).splitlines()
        refs = {name: sha for sha, name in (line.split("\t") for line in lines)}
        tags_on_commit = {name.removeprefix("refs/tags/") for name, sha in refs.items()
                          if not name.endswith("^{}") and refs.get(f"{name}^{{}}", sha) == commit}
        if tag not in tags_on_commit:
            raise ValueError(f"{tag} does not point to the checked-out commit on origin")
        verify_release_tag(tag, tags_on_commit)

    def create_draft(self, tag, commit, body):
        return json.loads(self.api(
            "--method", "POST", self.releases,
            "-f", f"tag_name={tag}", "-f", f"target_commitish={commit}",
            "-f", f"name=ClipboardPal {tag[1:]}", "-f", f"body={body}",
            "-F", "draft=true", "-F", "prerelease=false",
        ))

    def get_release(self, release_id):
        return json.loads(self.api(f"{self.releases}/{release_id}"))

    def delete_asset(self, asset_id):
        self.api("--method", "DELETE", f"{self.releases}/assets/{asset_id}")

    def upload(self, release_id, path):
        endpoint = f"https://uploads.github.com/{self.releases}/{release_id}/assets?name={quote(path.name)}"
        self.api("--method", "POST", "-H", "Content-Type: application/octet-stream", "--input", str(path), endpoint)

    def download_checksum(self, asset_id):
        return self.api("-H", "Accept: application/octet-stream", f"{self.releases}/assets/{asset_id}")

    def publish(self, release_id, tag):
        stable = stable_tags(release["tag_name"] for release in self.list_releases()
                             if not release["draft"] and not release["prerelease"])
        version = stable_tags([tag])[tag]
        latest = not any(published > version for published in stable.values())
        return json.loads(self.api("--method", "PATCH", f"{self.releases}/{release_id}",
                                   "-F", "draft=false", "-f", f"make_latest={str(latest).lower()}"))


def listed_assets(release):
    assets = {asset["name"]: asset for asset in release["assets"]}
    if len(assets) != len(release["assets"]):
        raise ValueError("Duplicate release asset names")
    return assets


def matching_asset(asset, digest, size):
    return (
        asset and asset["state"] == "uploaded"
        and asset["size"] == size and asset.get("digest") == f"sha256:{digest}"
    )


def release_marker(tag, commit):
    return f"{MARKER_PREFIX}{tag}:{commit} -->"


def release_markers(release):
    return [line for line in (release["body"] or "").splitlines() if MARKER_PREFIX in line]


def release_notes(tag, commit):
    """Include reviewed version notes when available, followed by installation and verification details."""
    path = Path(__file__).resolve().parents[2] / "docs" / "releases" / f"{tag[1:]}.md"
    changes = path.read_text(encoding="utf-8").strip() + "\n\n" if path.is_file() else ""
    if MARKER_PREFIX in changes:
        raise ValueError("Version notes must not contain a release marker")
    return f"{changes}{NOTES}\n{release_marker(tag, commit)}\n"


def verify_draft(draft, tag, commit):
    if (not draft["draft"] or draft["tag_name"] != tag or draft["prerelease"]
            or release_markers(draft) != [release_marker(tag, commit)]):
        raise ValueError(f"{tag} draft is not owned by this release pipeline for this commit")


def verify_published(api, release, tag, commit, *, allow_legacy=False):
    """Verify the stable release's provenance, assets and current tag target."""
    if release["draft"] or release["prerelease"] or release["tag_name"] != tag:
        raise ValueError("Expected a published stable release")
    markers = release_markers(release)
    if markers != [release_marker(tag, commit)] and not (allow_legacy and not markers):
        raise ValueError(f"{tag} published release does not match the pipeline marker for this commit")
    packages = [package for group in package_files(tag[1:]).values() for package in group]
    assets = listed_assets(release)
    if assets.keys() != set(packages) | {f"{name}.sha256sum" for name in packages}:
        raise ValueError("The published release has unexpected or missing assets")
    for package in packages:
        asset, checksum = assets[package], assets[f"{package}.sha256sum"]
        if (asset["state"] != "uploaded" or asset["size"] <= 0 or checksum["state"] != "uploaded"
                or not 0 < checksum["size"] <= 256):
            raise ValueError(f"Incomplete published asset pair for {package}")
        digest = checksum_digest(api.download_checksum(checksum["id"]), package)
        if asset.get("digest") != f"sha256:{digest}":
            raise ValueError(f"Published checksum does not match {package}")
    api.verify_tag(tag, commit)


def existing_release(api, tag, commit, *, allow_legacy=False):
    api.verify_tag(tag, commit)
    release = api.find_release(tag)
    if release:
        if release["draft"]:
            verify_draft(release, tag, commit)
        else:
            verify_published(api, release, tag, commit, allow_legacy=allow_legacy)
    return release


def publish_release(api, tag, commit, artifact_root):
    version = tag[1:]
    release = existing_release(api, tag, commit)
    if release and not release["draft"]:
        print(f"{tag} is already published with all eight packages")
        return

    verified = verify_packages(artifact_root, version)
    if not release:
        release = api.create_draft(tag, commit, release_notes(tag, commit))

    verify_draft(release, tag, commit)
    release_id = release["id"]
    assets = listed_assets(release)
    expected = {path.name for path in verified}
    if assets.keys() - expected:
        raise ValueError(f"{tag} draft has unexpected assets")

    for path, digest in verified.items():
        asset = assets.get(path.name)
        if matching_asset(asset, digest, path.stat().st_size):
            continue
        if asset:
            # Retry a failed upload or replace a draft asset rebuilt by a re-run.
            verify_draft(api.get_release(release_id), tag, commit)
            api.delete_asset(asset["id"])
        api.upload(release_id, path)

    draft = api.get_release(release_id)
    verify_draft(draft, tag, commit)
    assets = listed_assets(draft)
    if assets.keys() != expected or any(
        not matching_asset(assets[path.name], digest, path.stat().st_size)
        for path, digest in verified.items()
    ):
        raise ValueError("Draft upload is incomplete or has a different SHA-256 digest")
    api.verify_tag(tag, commit)
    published = api.publish(release_id, tag)
    verify_published(api, published, tag, commit)
    print(f"Published {tag} with all eight packages and their checksums")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("tag")
    parser.add_argument("commit")
    parser.add_argument("artifacts", type=Path, nargs="?")
    parser.add_argument("--legacy-read-only", action="store_true",
                        help="Check a published release from before provenance markers were introduced")
    args = parser.parse_args()
    if not args.tag.startswith("v") or not re.fullmatch(r"[a-f0-9]{40}", args.commit):
        parser.error("Expected vX.Y.Z and the full commit SHA")
    if args.legacy_read_only and args.artifacts is not None:
        parser.error("--legacy-read-only cannot be combined with publication")
    package_files(args.tag[1:])
    api = GitHub(os.environ["GITHUB_REPOSITORY"])
    if args.artifacts is not None:
        publish_release(api, args.tag, args.commit, args.artifacts)
    else:
        release = existing_release(api, args.tag, args.commit, allow_legacy=args.legacy_read_only)
        published = release is not None and not release["draft"]
        if args.legacy_read_only and not published:
            raise ValueError(f"{args.tag} is not a published release")
        print("published" if published else "pending")


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
