"""Synthetic release package and retry tests. No GitHub or desktop access."""

import copy
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "packaging/release"))
from msi import align_msi, verify_msi_layout
from packages import file_digest, next_tag, package_files, verify_format, verify_packages, version_number
from publish import GitHub, existing_release, publish_release, release_marker, release_notes


VERSION = "2.1.0"
TAG = f"v{VERSION}"
COMMIT = "a" * 40


def elf_header():
    return b"\x7fELF\x02\x01\x01\x00AI\x02" + bytes(7) + b"\x3e\x00"


def msi_fixture(*, major=4, tail=615, aligned=False, name="Synthetic stream"):
    size = 4096 if major == 4 else 512
    free, end = 0xFFFFFFFF, 0xFFFFFFFE
    payload_size = 4096 + tail
    payload_sectors = (payload_size + size - 1) // size
    header = bytearray(size)
    header[:8] = bytes.fromhex("d0cf11e0a1b11ae1")
    struct.pack_into("<5H", header, 24, 0x3E, major, 0xFFFE, size.bit_length() - 1, 6)
    struct.pack_into("<9I", header, 40, int(major == 4), 1, 1, 0, 4096, 2, 1, end, 0)
    struct.pack_into("<109I", header, 76, 0, *([free] * 108))

    fat = [0xFFFFFFFD, end, end, end] + list(range(5, 4 + payload_sectors)) + [end]
    fat_sector = struct.pack(f"<{size // 4}I", *fat, *([free] * (size // 4 - len(fat))))
    mini_fat = struct.pack(f"<{size // 4}I", end, *([free] * (size // 4 - 1)))
    mini_stream = b"m" + bytes(size - 1)

    def entry(label, kind, start, length, *, right=free, child=free):
        value = bytearray(128)
        text = label.encode("utf-16le") + b"\0\0"
        value[:len(text)] = text
        struct.pack_into("<HBBIII", value, 64, len(text), kind, 1, free, right, child)
        struct.pack_into("<IQ", value, 116, start, length)
        return value

    root = entry("Root Entry", 5, 3, 64, child=1)
    root[80:96] = bytes.fromhex("84100c0000000000c000000000000046")
    directory = (root + entry(name, 2, 4, payload_size, right=2)
                 + entry("Synthetic mini stream", 2, 0, 1) + bytes(size - 384))
    package = header + fat_sector + directory + mini_fat + mini_stream + b"r" * payload_size
    if aligned:
        package += bytes(-len(package) % size)
    return bytes(package)


def write_package(path):
    if path.suffix == ".msi":
        path.write_bytes(msi_fixture(aligned=True))
    elif path.suffix == ".dmg":
        path.write_bytes(b"synthetic dmg" + b"koly" + bytes(508))
    elif path.suffix == ".AppImage":
        path.write_bytes(elf_header() + b"synthetic appimage")
    elif path.name.endswith("-linux-x64.zip"):
        with zipfile.ZipFile(path, "w") as archive:
            executable = zipfile.ZipInfo("ClipboardPal")
            executable.external_attr = 0o100755 << 16
            archive.writestr(executable, elf_header() + b"synthetic elf")
    else:
        with zipfile.ZipFile(path, "w") as archive:
            machine = b"\x64\x86" if path.name.endswith("-win64.zip") else b"\x4c\x01"
            archive.writestr("ClipboardPal.exe", b"MZ" + bytes(58) + b"\x40\0\0\0PE\0\0" + machine)


def write_checksum(path):
    ending = "\r\n" if "-win" in path.name else "\n"
    path.with_name(path.name + ".sha256sum").write_bytes(
        f"{file_digest(path)}  {path.name}{ending}".encode()
    )


class GitHubFixture:
    """Track draft state and optionally fail after GitHub has reserved an asset."""

    def __init__(self):
        self.release = None
        self.contents = {}
        self.fail_upload = None
        self.bad_digest = None
        self.published = 0
        self.created = 0
        self.uploads = []
        self.deleted = []
        self.tag_commit = COMMIT

    def verify_tag(self, tag, commit):
        if tag != TAG or commit != self.tag_commit:
            raise ValueError("Tag mismatch")

    def find_release(self, tag):
        return copy.deepcopy(self.release)

    def create_draft(self, tag, commit, body):
        self.created += 1
        self.release = {"id": 100, "tag_name": tag, "body": body, "draft": True,
                        "prerelease": False, "assets": []}
        return copy.deepcopy(self.release)

    def get_release(self, release_id):
        return copy.deepcopy(self.release)

    def delete_asset(self, asset_id):
        self.deleted.append(asset_id)
        self.release["assets"] = [asset for asset in self.release["assets"] if asset["id"] != asset_id]

    def upload(self, release_id, path):
        if not self.release["draft"]:
            raise AssertionError("Upload attempted after publication")
        self.uploads.append(path.name)
        asset_id = len(self.uploads)
        if path.name == self.fail_upload:
            self.release["assets"].append({
                "id": asset_id, "name": path.name, "state": "starter", "size": 0, "digest": None
            })
            raise RuntimeError("Simulated interruption during upload")
        self.contents[asset_id] = path.read_bytes()
        digest = "0" * 64 if path.name == self.bad_digest else file_digest(path)
        self.release["assets"].append({
            "id": asset_id, "name": path.name, "state": "uploaded",
            "size": path.stat().st_size, "digest": f"sha256:{digest}",
        })

    def download_checksum(self, asset_id):
        return self.contents[asset_id]

    def publish(self, release_id, tag):
        self.published += 1
        self.release["draft"] = False
        return copy.deepcopy(self.release)


class ReleaseTest(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.api = GitHubFixture()
        self.paths = {}
        for folder, packages in package_files(VERSION).items():
            (self.root / folder).mkdir()
            for package in packages:
                path = self.root / folder / package
                write_package(path)
                write_checksum(path)
                self.paths[package] = path
        self.msi = self.paths[f"ClipboardPal-{VERSION}-win64.msi"]
        self.win_zip = self.paths[f"ClipboardPal-{VERSION}-win64.zip"]

    def test_version_notes_preserve_download_instructions_and_a_single_marker(self):
        for tag, heading in (("v2.1.0", "## ClipboardPal 2.1"),
                             ("v2.1.1", "## ClipboardPal 2.1.1"), ("v2.2.0", "## ClipboardPal 2.2.0"),
                             ("v75.77.200", None)):
            with self.subTest(tag=tag):
                notes = release_notes(tag, "a" * 40)
                self.assertEqual(notes.count("<!-- clipboardpal-release:"), 1)
                self.assertEqual(notes.splitlines()[-1], release_marker(tag, "a" * 40))
                self.assertIn(".sha256sum", notes)
                if heading:
                    self.assertEqual(notes.splitlines()[0], heading)
                else:
                    self.assertNotIn("## ClipboardPal", notes)

    def test_exact_package_set_and_windows_crlf(self):
        self.assertEqual(len(verify_packages(self.root, VERSION)), 16)

    def test_missing_and_unexpected_artifacts(self):
        (self.root / "wrong-producer").mkdir()
        with self.assertRaisesRegex(ValueError, "five named"):
            verify_packages(self.root, VERSION)
        (self.root / "wrong-producer").rmdir()
        self.msi.unlink()
        with self.assertRaisesRegex(ValueError, "missing files"):
            verify_packages(self.root, VERSION)

    def test_download_digest_mismatch_and_wrong_checksum_filename(self):
        self.msi.write_bytes(b"damaged")
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            verify_packages(self.root, VERSION)
        checksum = self.msi.with_name(self.msi.name + ".sha256sum")
        checksum.write_bytes(b"1" * 64 + b"  other.msi\n")
        with self.assertRaisesRegex(ValueError, "Invalid checksum file"):
            verify_packages(self.root, VERSION)

    def test_release_verifier_rejects_partial_msi_even_with_a_matching_checksum(self):
        partial = msi_fixture()
        self.msi.write_bytes(partial)
        write_checksum(self.msi)
        with self.assertRaisesRegex(ValueError, "not aligned"):
            verify_packages(self.root, VERSION)
        self.assertEqual(self.msi.read_bytes(), partial)

    def test_truncated_dmg_with_fresh_checksum_is_rejected(self):
        dmg = self.paths[f"ClipboardPal-{VERSION}-macos-arm64.dmg"]
        dmg.write_bytes(b"koly")
        write_checksum(dmg)
        with self.assertRaisesRegex(ValueError, "Truncated disk image"):
            verify_packages(self.root, VERSION)

    def test_wrong_windows_architecture_with_fresh_checksum_is_rejected(self):
        other = self.paths[f"ClipboardPal-{VERSION}-win32.zip"]
        self.win_zip.write_bytes(other.read_bytes())
        write_checksum(self.win_zip)
        with self.assertRaisesRegex(ValueError, "wrong-architecture"):
            verify_packages(self.root, VERSION)

    def test_corrupted_zip_payload_with_fresh_checksum_is_rejected(self):
        contents = self.win_zip.read_bytes()
        # Corrupt the DOS header's unused bytes while preserving the ZIP structure.
        self.win_zip.write_bytes(contents.replace(b"MZ" + bytes(10), b"MZ\x01" + bytes(9), 1))
        write_checksum(self.win_zip)
        with self.assertRaises(zipfile.BadZipFile):
            verify_packages(self.root, VERSION)

    def test_upload_interruption_keeps_draft_and_retry_keeps_matching_assets(self):
        self.api.fail_upload = self.win_zip.name
        with self.assertRaisesRegex(RuntimeError, "interruption"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.assertTrue(self.api.release["draft"])
        self.assertEqual(self.api.published, 0)
        self.assertEqual(self.api.uploads.count(self.msi.name), 1)

        self.api.fail_upload = None
        publish_release(self.api, TAG, COMMIT, self.root)
        self.assertFalse(self.api.release["draft"])
        self.assertEqual(len(self.api.release["assets"]), 16)
        self.assertEqual(self.api.deleted, [3])
        self.assertEqual(self.api.uploads.count(self.msi.name), 1)
        self.assertEqual(self.api.created, 1)
        self.assertEqual(self.api.published, 1)

    def test_retry_replaces_rebuilt_draft_assets_and_never_touches_published_assets(self):
        self.api.fail_upload = self.win_zip.name
        with self.assertRaises(RuntimeError):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.api.fail_upload = None
        rebuilt = bytearray(self.msi.read_bytes())
        rebuilt[-4096] = 0x42
        self.msi.write_bytes(rebuilt)
        write_checksum(self.msi)
        publish_release(self.api, TAG, COMMIT, self.root)
        self.assertEqual(self.api.deleted, [1, 2, 3])
        self.assertEqual(self.api.uploads.count(self.msi.name), 2)

        # A published re-run succeeds even after workflow artifacts have expired.
        publish_release(self.api, TAG, COMMIT, self.root / "expired")
        self.assertEqual(self.api.created, 1)
        self.assertEqual(self.api.published, 1)
        self.assertEqual(self.api.uploads.count(self.msi.name), 2)

    def test_wrong_uploaded_digest_blocks_publication(self):
        self.api.bad_digest = self.msi.name
        with self.assertRaisesRegex(ValueError, "different SHA-256"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.assertTrue(self.api.release["draft"])
        self.assertEqual(len(self.api.release["assets"]), 16)
        self.assertEqual(self.api.published, 0)

    def test_incomplete_published_release_fails_without_writes(self):
        publish_release(self.api, TAG, COMMIT, self.root)
        self.api.release["assets"].pop()
        with self.assertRaisesRegex(ValueError, "unexpected or missing"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.assertEqual(self.api.published, 1)
        self.assertEqual(len(self.api.uploads), 16)

    def test_markerless_release_requires_explicit_legacy_read_only_mode(self):
        publish_release(self.api, TAG, COMMIT, self.root)
        self.api.release["body"] = "Legacy release notes"
        with self.assertRaisesRegex(ValueError, "pipeline marker"):
            publish_release(self.api, TAG, COMMIT, self.root)
        with self.assertRaisesRegex(ValueError, "pipeline marker"):
            existing_release(self.api, TAG, COMMIT)
        self.assertFalse(existing_release(self.api, TAG, COMMIT, allow_legacy=True)["draft"])
        self.assertEqual(self.api.created, 1)
        self.assertEqual(self.api.published, 1)
        self.assertEqual(len(self.api.uploads), 16)

    def test_published_wrong_duplicate_or_foreign_marker_is_rejected(self):
        publish_release(self.api, TAG, COMMIT, self.root)
        for body in (release_marker(TAG, "b" * 40), release_marker("v2.1.1", COMMIT),
                     f"{release_marker(TAG, COMMIT)}\n{release_marker(TAG, 'b' * 40)}"):
            self.api.release["body"] = body
            with self.subTest(body=body), self.assertRaisesRegex(ValueError, "pipeline marker"):
                existing_release(self.api, TAG, COMMIT, allow_legacy=True)

    def test_checks_marker_returned_by_github_after_publication(self):
        original = self.api.publish

        def publish_without_marker(*args):
            published = original(*args)
            published["body"] = ""
            return published

        with patch.object(self.api, "publish", side_effect=publish_without_marker):
            with self.assertRaisesRegex(ValueError, "pipeline marker"):
                publish_release(self.api, TAG, COMMIT, self.root)

    def test_checks_remote_tag_again_after_publication(self):
        original = self.api.publish

        def publish_and_move_tag(*args):
            published = original(*args)
            self.api.tag_commit = "b" * 40
            return published

        with patch.object(self.api, "publish", side_effect=publish_and_move_tag):
            with self.assertRaisesRegex(ValueError, "Tag mismatch"):
                publish_release(self.api, TAG, COMMIT, self.root)

    def test_missing_package_or_wrong_tag_never_creates_a_draft(self):
        self.api.tag_commit = "b" * 40
        with self.assertRaisesRegex(ValueError, "Tag mismatch"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.api.tag_commit = COMMIT
        self.msi.unlink()
        with self.assertRaisesRegex(ValueError, "missing files"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.assertIsNone(self.api.release)

    def test_foreign_draft_is_left_alone(self):
        self.api.create_draft(TAG, COMMIT, "Manual draft")
        with self.assertRaisesRegex(ValueError, "not owned"):
            publish_release(self.api, TAG, COMMIT, self.root)
        self.assertEqual(self.api.uploads, [])
        self.assertEqual(self.api.deleted, [])
        self.assertTrue(self.api.release["draft"])


class MsiTest(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.path = Path(scratch.name) / "ClipboardPal-fixture.msi"

    def test_cli_aligns_only_unused_tail_and_is_idempotent(self):
        script = Path(__file__).resolve().parents[2] / "packaging/release/packages.py"
        for tail in (611, 615):
            partial = msi_fixture(tail=tail)
            self.path.write_bytes(partial)
            command = [sys.executable, "-B", str(script), "align-msi", str(self.path)]
            first = subprocess.run(command, capture_output=True, check=True)
            padded = partial + bytes(4096 - tail)
            self.assertIn(f"added {4096 - tail} alignment bytes".encode(), first.stdout)
            self.assertEqual(self.path.read_bytes(), padded)
            verify_format(self.path)
            second = subprocess.run(command, capture_output=True, check=True)
            self.assertIn(b"added 0 alignment bytes", second.stdout)
            self.assertEqual(self.path.read_bytes(), padded)

    def test_aligned_cfb_v3_and_v4_are_accepted_and_unchanged(self):
        for major in (3, 4):
            aligned = msi_fixture(major=major, aligned=True)
            self.path.write_bytes(aligned)
            verify_format(self.path)
            self.assertEqual(align_msi(self.path), 0)
            self.assertEqual(self.path.read_bytes(), aligned)

    def test_removing_an_entire_final_sector_cannot_hide_missing_data(self):
        for aligned in (False, True):
            original = msi_fixture(aligned=aligned)
            complete_prefix = original[:6 * 4096]
            self.path.write_bytes(complete_prefix)
            with self.subTest(aligned=aligned):
                with self.assertRaisesRegex(ValueError, "FAT metadata|sector chain"):
                    align_msi(self.path)
                with self.assertRaisesRegex(ValueError, "FAT metadata|sector chain"):
                    verify_format(self.path)
                self.assertEqual(self.path.read_bytes(), complete_prefix)

    def test_rejects_an_invalid_aligned_header_root_or_sector_bounds(self):
        aligned = msi_fixture(aligned=True)
        for offset, value, message in (
            (0, 0, "header"), (28, 0, "header"), (30, 0, "header"),
            (44, 0, "bounds"), (48, 0, "bounds"), (76, 254, "bounds"),
            (8192 + 66, 2, "root storage CLSID"), (8192 + 80, 0, "root storage CLSID"),
        ):
            data = bytearray(aligned)
            data[offset] = value
            self.path.write_bytes(data)
            with self.subTest(offset=offset), self.assertRaisesRegex(ValueError, message):
                verify_format(self.path)

    def test_rejects_packages_larger_than_the_updater_limit(self):
        with patch("msi.read_at") as read_at:
            self.path.write_bytes(msi_fixture())
            with self.path.open("rb") as stream, patch.object(stream, "seek", return_value=512 * 1024 * 1024 + 1):
                with self.assertRaisesRegex(ValueError, "updater's package bounds"):
                    verify_msi_layout(stream)
        read_at.assert_not_called()

    def test_no_padding_for_unsupported_layout_or_unproven_eof(self):
        partial = msi_fixture()
        size = 4096

        def mutate(offset, value):
            data = bytearray(partial)
            struct.pack_into("<I", data, offset, value)
            return bytes(data)

        # Point the directory at the partial final sector with its root entry intact.
        directory_at_eof = bytearray(mutate(48, 5))
        directory_at_eof[6 * size:] = partial[2 * size:2 * size + 615]

        for label, data, message in (
            ("truncated data", partial[:-1], "EOF"),
            ("trailing nonstream data", partial + b"x", "EOF"),
            ("partial v3", msi_fixture(major=3), "Unsupported MSI sector layout"),
            ("external DIFAT", mutate(72, 1), "Unsupported MSI sector layout"),
            ("metadata cap directory", mutate(40, 17), "directory or MiniFAT length"),
            ("metadata cap mini FAT", mutate(64, 17), "directory or MiniFAT length"),
            ("partial FAT", mutate(76, 5), "incomplete or out-of-range FAT"),
            ("partial directory", directory_at_eof, "Truncated MSI compound file metadata"),
            ("regular FAT cycle", mutate(size + 4 * 4, 4), "cyclic MSI sector chain"),
            ("mini FAT cycle", mutate(3 * size, 0), "does not end"),
            ("directory cycle", mutate(2 * size + 128 + 72, 1), "cyclic MSI directory"),
            ("orphan stream", mutate(2 * size + 76, 0xFFFFFFFF), "unreachable stream"),
            ("signed MSI", msi_fixture(name="\x05DigitalSignature"), "before signing"),
        ):
            self.path.write_bytes(data)
            with self.subTest(label=label), self.assertRaisesRegex(ValueError, message):
                align_msi(self.path)
            self.assertEqual(self.path.read_bytes(), data, label)


class VersionTest(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.project = Path(scratch.name) / "ClipboardPal.App.csproj"
        self.write_project_version(VERSION)

    def write_project_version(self, version):
        self.project.write_text(f"<Project><PropertyGroup><Version>{version}</Version></PropertyGroup></Project>")

    def test_stable_patch_order_and_initial_version(self):
        self.assertEqual(next_tag(["v2.1.0", "v2.0.88", "v2.10.1", "v9.0.0-rc.3"], [], self.project), "v2.10.2")
        self.assertEqual(next_tag(["vpreview"], [], self.project), "v2.1.0")
        self.write_project_version("0.9.0")
        self.assertEqual(next_tag(["vpreview"], [], self.project), "v1.0.0")

    def test_project_version_sets_release_floor(self):
        self.assertEqual(next_tag(["v2.0.5"], [], self.project), "v2.1.0")
        self.assertEqual(next_tag(["v2.1.0"], [], self.project), "v2.1.1")
        self.assertEqual(next_tag(["v2.0.65535"], [], self.project), "v2.1.0")

    def test_rejects_missing_conditional_multiple_and_invalid_project_versions(self):
        for contents in (
            "<Project/>",
            "<Project><PropertyGroup><Version Condition='true'>2.1.0</Version></PropertyGroup></Project>",
            "<Project><PropertyGroup Condition='true'><Version>2.1.0</Version></PropertyGroup></Project>",
            "<Project><PropertyGroup><Version>2.1.0</Version><Version>2.1.1</Version></PropertyGroup></Project>",
            "<Project><PropertyGroup><Version>2.1.0-preview</Version></PropertyGroup></Project>",
        ):
            self.project.write_text(contents)
            with self.subTest(contents=contents), self.assertRaises(ValueError):
                next_tag(["v2.0.5"], [], self.project)

    def test_reuse_commit_tag_even_after_newer_release(self):
        self.assertEqual(next_tag(["v2.1.0", "v2.1.2"], ["v2.1.0"], self.project), "v2.1.0")
        with self.assertRaisesRegex(ValueError, "multiple stable release"):
            next_tag(["v2.1.0", "v2.1.1"], ["v2.1.0", "v2.1.1"], self.project)

    def test_invalid_manual_input_and_msi_limits(self):
        for version in ("", "2.1.0-rc", "2.01.0", "256.0.0", "2.256.0", "2.0.65536", "2.1.0\n"):
            with self.subTest(version=version), self.assertRaises(ValueError):
                version_number(version)
        with self.assertRaisesRegex(ValueError, "exceeds Windows Installer"):
            next_tag(["v2.1.65535"], [], self.project)

    def test_cli_fails_for_invalid_version(self):
        script = Path(__file__).resolve().parents[2] / "packaging/release/packages.py"
        result = subprocess.run([sys.executable, "-B", str(script), "version", "2.0.0-invalid"],
                                capture_output=True, check=False)
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(result.stdout, b"")

    def test_read_only_flag_rejects_assets_before_any_github_access(self):
        script = Path(__file__).resolve().parents[2] / "packaging/release/publish.py"
        result = subprocess.run([sys.executable, "-B", str(script), "--legacy-read-only", TAG, COMMIT, "artifacts"],
                                capture_output=True, check=False)
        self.assertNotEqual(result.returncode, 0)
        self.assertIn(b"--legacy-read-only cannot be combined with publication", result.stderr)

    def test_remote_tag_check_peels_annotated_tags_and_rejects_multiple_stable_tags(self):
        api = GitHub("owner/repository")
        annotated = f"{'b' * 40}\trefs/tags/{TAG}\n{COMMIT}\trefs/tags/{TAG}^{{}}\n"
        preview = f"{COMMIT}\trefs/tags/v2.2.0-preview\n"
        with patch("publish.subprocess.check_output", return_value=annotated + preview):
            api.verify_tag(TAG, COMMIT)
            with self.assertRaisesRegex(ValueError, "does not point"):
                api.verify_tag(TAG, "b" * 40)
        with patch("publish.subprocess.check_output", return_value=annotated + f"{COMMIT}\trefs/tags/v2.2.0\n"):
            with self.assertRaisesRegex(ValueError, "multiple stable release"):
                api.verify_tag(TAG, COMMIT)

    def test_publishing_an_old_retry_does_not_move_latest_backwards(self):
        api = GitHub("owner/repository")
        with patch.object(api, "list_releases", return_value=[
            {"tag_name": "v2.1.1", "draft": False, "prerelease": False},
            {"tag_name": "v2.2.0", "draft": True, "prerelease": False},
        ]), patch.object(api, "api", return_value=b"{}") as request:
            api.publish(100, TAG)
            self.assertEqual(request.call_args.args[-1], "make_latest=false")
            api.publish(100, "v2.1.2")
            self.assertEqual(request.call_args.args[-1], "make_latest=true")


class BranchTest(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.repository = Path(__file__).resolve().parents[2]
        (self.root / "packaging").symlink_to(self.repository / "packaging", target_is_directory=True)
        project = self.root / "src/ClipboardPal.App/ClipboardPal.App.csproj"
        project.parent.mkdir(parents=True)
        project.write_text("<Project><PropertyGroup><Version>2.1.0</Version></PropertyGroup></Project>")
        git = self.root / "git"
        git.write_text('''#!/bin/bash
case "$*" in
  'rev-parse HEAD') printf '%s\\n' "$FIXTURE_COMMIT" ;;
  'merge-base --is-ancestor '*) [[ "$FIXTURE_MAIN" == yes ]] ;;
  'tag --list') printf '%s\\n' v2.0.5 ;;
  'tag --points-at '*) ;;
  'ls-remote origin refs/heads/release') printf '%s\\trefs/heads/release\\n' "$FIXTURE_TIP" ;;
  'fetch origin --prune '*) ;;
  'push origin '*) printf '%s\\n' "$*" >> "$FIXTURE_GIT_WRITES" ;;
  *) exit 98 ;;
esac
''')
        git.chmod(0o700)
        self.output = self.root / "github-output"
        self.writes = self.root / "git-writes"

    def run_branch(self, mode, *, in_main="yes", tip=COMMIT):
        return subprocess.run(["bash", self.repository / "packaging/release/branch.sh", mode], cwd=self.root,
                              capture_output=True, check=False, env={
                                  "PATH": f"{self.root}:{Path(sys.executable).parent}:/usr/bin:/bin",
                                  "PYTHONDONTWRITEBYTECODE": "1",
                                  "GITHUB_OUTPUT": str(self.output), "FIXTURE_GIT_WRITES": str(self.writes),
                                  "FIXTURE_COMMIT": COMMIT, "FIXTURE_MAIN": in_main, "FIXTURE_TIP": tip,
                              })

    def test_plans_read_only_and_reserves_project_version_only_in_reserve_mode(self):
        result = self.run_branch("plan")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.output.read_text(), "ready=true\n")
        self.assertFalse(self.writes.exists())
        result = self.run_branch("reserve")
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.output.read_text().splitlines()[-2:], ["tag=v2.1.0", "version=2.1.0"])
        self.assertEqual(self.writes.read_text(), f"push origin {COMMIT}:refs/tags/v2.1.0\n")

    def test_both_modes_refuse_non_main_and_skip_a_superseded_tip(self):
        for mode in ("plan", "reserve"):
            result = self.run_branch(mode, in_main="no")
            self.assertNotEqual(result.returncode, 0)
            self.assertIn(b"merged into main", result.stderr)
            result = self.run_branch(mode, tip="b" * 40)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertIn(b"superseded", result.stdout)
        self.assertFalse(self.output.exists())
        self.assertFalse(self.writes.exists())


if __name__ == "__main__":
    with patch("builtins.print"):
        unittest.main()
