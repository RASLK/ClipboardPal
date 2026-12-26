"""Validate the common version and release package contracts."""

import argparse
import hashlib
from pathlib import Path
import re
import sys
from xml.etree import ElementTree
import zipfile

from msi import align_msi, verify_msi_layout


PACKAGES = {
    "windows-win64": ("win64.msi", "win64.zip"),
    "windows-win32": ("win32.msi", "win32.zip"),
    "macos-macos-arm64": ("macos-arm64.dmg",),
    "macos-macos-intel": ("macos-intel.dmg",),
    "linux-x64": ("linux-x64.AppImage", "linux-x64.zip"),
}


def version_number(value):
    # MSI uses three components, with limits smaller than .NET's version range.
    if not re.fullmatch(r"(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,2})\.(0|[1-9][0-9]{0,4})", value):
        raise ValueError(f"Expected a stable three-component version, got {value!r}")
    parts = tuple(map(int, value.split(".")))
    if any(part > limit for part, limit in zip(parts, (255, 255, 65535))):
        raise ValueError(f"Version {value} exceeds Windows Installer limits")
    return parts


def stable_tags(tags):
    result = {}
    for tag in tags:
        if tag.startswith("v"):
            try:
                result[tag] = version_number(tag[1:])
            except ValueError:
                continue
    return result


def project_version(project):
    versions = [(group, node) for group in ElementTree.parse(project).findall("./PropertyGroup")
                for node in group.findall("./Version")]
    if len(versions) != 1:
        raise ValueError("Expected one explicit Version in the app project")
    group, node = versions[0]
    if "Condition" in group.attrib or "Condition" in node.attrib:
        raise ValueError("Expected an unconditional Version in the app project")
    return version_number((node.text or "").strip())


def tagged_version(tags_on_commit):
    existing = stable_tags(tags_on_commit)
    if len(existing) > 1:
        raise ValueError("This commit already has multiple stable release tags")
    return next(iter(existing), None)


def verify_release_tag(tag, tags_on_commit):
    if tagged_version(tags_on_commit) != tag:
        raise ValueError(f"{tag} is not the stable release tag for this commit")


def next_tag(tags, tags_on_commit, project):
    existing = tagged_version(tags_on_commit)
    if existing:
        return existing
    versions = stable_tags(tags)
    next_patch = (1, 0, 0)
    if versions:
        major, minor, patch = max(versions.values())
        next_patch = (major, minor, patch + 1)
    version = ".".join(map(str, max(project_version(project), next_patch)))
    version_number(version)
    return "v" + version


def package_files(version):
    version_number(version)
    return {
        f"ClipboardPal-{artifact}": [f"ClipboardPal-{version}-{suffix}" for suffix in suffixes]
        for artifact, suffixes in PACKAGES.items()
    }


def file_digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def checksum_digest(contents, package):
    match = re.fullmatch(rb"([0-9a-fA-F]{64}) [ *]" + re.escape(package.encode()) + rb"\r?\n?", contents)
    if not match:
        raise ValueError(f"Invalid checksum file for {package}")
    return match[1].decode().lower()


def elf_x64(header):
    return header[:7] == b"\x7fELF\x02\x01\x01" and header[18:20] == b"\x3e\x00"


def verify_zip(path):
    linux = path.name.endswith("-linux-x64.zip")
    executable_name = "ClipboardPal" if linux else "ClipboardPal.exe"
    failed = f"Invalid or wrong-architecture executable in {path.name}"
    with zipfile.ZipFile(path) as archive:
        if archive.namelist() != [executable_name]:
            raise ValueError(f"Expected only {executable_name} in {path.name}")
        info = archive.getinfo(executable_name)
        with archive.open(info) as executable:
            header = executable.read(64)
            if linux:
                if not elf_x64(header) or not (info.external_attr >> 16) & 0o111:
                    raise ValueError(failed)
            else:
                if header[:2] != b"MZ" or len(header) != 64:
                    raise ValueError(failed)
                offset = int.from_bytes(header[60:64], "little")
                if not 64 <= offset <= 65536:
                    raise ValueError(failed)
                executable.seek(offset)
                machine = b"\x64\x86" if path.name.endswith("-win64.zip") else b"\x4c\x01"
                if executable.read(6) != b"PE\x00\x00" + machine:
                    raise ValueError(failed)
        if archive.testzip() is not None:
            raise ValueError(f"Corrupted executable in {path.name}")


def verify_format(path):
    if path.suffix == ".zip":
        verify_zip(path)
        return
    with path.open("rb") as stream:
        if path.suffix == ".msi":
            try:
                verify_msi_layout(stream)
            except ValueError as error:
                raise ValueError(f"{path.name}: {error}") from error
            return
        if path.suffix == ".dmg":
            if path.stat().st_size <= 512:
                raise ValueError(f"Truncated disk image {path.name}")
            stream.seek(-512, 2)
            valid = stream.read(4) == b"koly"
        else:
            header = stream.read(20)
            valid = elf_x64(header) and header[8:11] == b"AI\x02"
    if not valid:
        raise ValueError(f"Unexpected package format for {path.name}")


def verify_packages(root, version):
    """Return all verified paths and digests, preserving the producing job boundary."""
    by_artifact = package_files(version)
    if {path.name for path in root.iterdir()} != by_artifact.keys():
        raise ValueError("Expected five named packaging artifacts")
    verified = {}
    for artifact, packages in by_artifact.items():
        folder = root / artifact
        expected = set(packages) | {f"{package}.sha256sum" for package in packages}
        if {path.name for path in folder.iterdir()} != expected:
            raise ValueError(f"Unexpected or missing files in {artifact}")
        for package in packages:
            path = folder / package
            checksum = folder / f"{package}.sha256sum"
            if path.stat().st_size == 0 or checksum.stat().st_size > 256:
                raise ValueError(f"Invalid package or checksum size for {package}")
            digest = file_digest(path)
            if checksum_digest(checksum.read_bytes(), package) != digest:
                raise ValueError(f"SHA-256 mismatch for {package}")
            verify_format(path)
            verified[path] = digest
            verified[checksum] = file_digest(checksum)
            print(f"Verified {package}")
    return verified


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    check_version = commands.add_parser("version")
    check_version.add_argument("value")
    choose_tag = commands.add_parser("next-tag")
    choose_tag.add_argument("--project", required=True, type=Path)
    choose_tag.add_argument("tags")
    choose_tag.add_argument("tags_on_commit")
    tag_check = commands.add_parser("verify-tag")
    tag_check.add_argument("tag")
    tag_check.add_argument("tags_on_commit")
    verify = commands.add_parser("verify")
    verify.add_argument("version")
    verify.add_argument("root", type=Path)
    align = commands.add_parser("align-msi", help="Pad the unused end of an unsigned WiX package sector")
    align.add_argument("package", type=Path)
    args = parser.parse_args()
    if args.command == "version":
        version = args.value.removeprefix("v")
        version_number(version)
        print(version)
    elif args.command == "next-tag":
        print(next_tag(args.tags.splitlines(), args.tags_on_commit.splitlines(), args.project))
    elif args.command == "verify-tag":
        verify_release_tag(args.tag, args.tags_on_commit.splitlines())
    elif args.command == "align-msi":
        padding = align_msi(args.package)
        print(f"{args.package.name}: added {padding} alignment bytes")
    else:
        verify_packages(args.root, args.version)


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, ElementTree.ParseError, zipfile.BadZipFile) as error:
        sys.exit(str(error))
