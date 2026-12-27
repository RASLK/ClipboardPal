# Releasing ClipboardPal

Use one stable version and one commit for a release. The application version comes from [ClipboardPal.App.csproj](../src/ClipboardPal.App/ClipboardPal.App.csproj). Keep the three components within Windows Installer limits. Check the [release goals](RELEASE-GOALS.ru.md) and [acceptance matrix](WORKFLOWS.md#release-acceptance-for-21) before publishing.

| Trigger | Work performed | Public output |
| --- | --- | --- |
| Pull request | [CI](../.github/workflows/ci.yml) runs Debug and Release, builds self-contained applications on Linux, Windows and macOS, and runs Linux X11, codec and OCR checks | Three test builds available as Actions artifacts for seven days |
| Push to `main` | Same verification and executable builds | Test reports |
| [Release](../.github/workflows/release.yml) from Run workflow | Rehearses the chosen version on the selected ref, builds all packages and checks their contents and sums | Temporary build artifacts only |
| Push a new stable tag | Checks that the tagged commit is in `main`, runs CI and [package jobs](../.github/workflows/release-pack.yml), then verifies a draft before publishing | One GitHub Release |
| Push to `release` | [Branch workflow](../.github/workflows/release-branch.yml) checks ancestry and reuses an existing release or reserves a version after CI | An already published commit is only verified. For a fresh commit the version is the greater of the project version and the next patch |

## Prepare

1. Inspect the worktree and run `git diff --check`. Check [platform requirements](../README.md#install), compatibility with existing local profiles and the release notes in [publish.py](../packaging/release/publish.py). Keep personal data and actual screenshots out of fixtures.
2. Run `dotnet test ClipboardPal.sln -c Debug -warnaserror:AVLN3001` and `dotnet test ClipboardPal.sln -c Release -warnaserror:AVLN3001`. Use the trusted codec paths from [AGENTS.md](../AGENTS.md). Run `python3 -B tests/release/test_release.py`, `python3 -B tests/release/test_guides.py` and `python3 -B benchmarks/test_interaction.py`. Check executed counts, skips and any affected native paths. The [macOS monitor simulation](WORKFLOWS.md#unattended-macos-focus-test) checks the observation schedule separately from a native desktop run.
3. Commit reviewed changes. Push the candidate to `main` when authorized. Verify the commit of all three CI jobs. Rehearse the same SHA using **Actions → Release → Run workflow** and the three-part version without the leading v. If the branch advances, compare the actual run SHA before proceeding.
4. Choose one publication trigger. For a planned version, create an annotated tag such as `v2.1.1` on the verified SHA and push that tag explicitly. For branch automation advance `release` to a verified `main` commit. The branch workflow owns the tag and publication together. Its token-created tag does not require another workflow run.

## Check installer compatibility

The Windows packaging job runs `align-msi` on its unsigned WiX output before validation, any future signing and checksum generation. WiX can stop at the last byte of a stream. The updater in ClipboardPal 2.1.0 expects complete sectors. Only unused [final-sector bytes](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-cfb/b089deda-be20-4b4a-aad5-fbe68bb19672) may be filled with zeroes. A missing stream byte requires a new build. Never modify a downloaded, signed or published installer.

The [verification job](../.github/workflows/release-pack.yml) runs for both rehearsal and publication. It downloads the five artifact directories, checks all eight package and checksum pairs, then exercises the updater from the tagged source against the five installable formats. An empty or skipped test result blocks publication. The regular unit suite skips this one integration test until real artifacts are available.

To repeat the check, preserve the artifact directory structure under `artifacts/` and set both variables for the test process. No installer is launched.

```sh
CLIPBOARDPAL_RELEASE_VERSION=2.1.1 CLIPBOARDPAL_RELEASE_PACKAGES="$PWD/artifacts" \
  dotnet test ClipboardPal.sln -c Release --filter FullyQualifiedName~PackagedInstallerTests
```

## Verify and recover

[Publication](../.github/workflows/release-publish.yml) consumes the packages from the same run. Expect four Windows packages (MSI and portable ZIP for x64 and x86), two macOS DMGs (Apple Silicon and Intel), and two Linux x64 packages (AppImage and ZIP). Each needs a matching `.sha256sum`. The macOS application has an ad hoc signature and is not notarized. Run installers only on dedicated test systems.

After publication, fetch tags and use the read-only verification command below from a checkout with the correct origin and GitHub CLI access. It checks the release marker, current tag target, asset names, sizes, transfer states and each checksum against GitHub's package digest. For older releases created without a marker, the explicit `--legacy-read-only` switch permits verification only.

```sh
tag=v2.1.1
commit=$(git rev-parse "$tag^{commit}")
GITHUB_REPOSITORY=RASLK/ClipboardPal python3 -B packaging/release/publish.py "$tag" "$commit"
```

Expect `published` and verify the [public release](https://github.com/RASLK/ClipboardPal/releases) is stable. A `pending` result requires investigation. Read the failed step and compare the tag, draft marker and assets before retrying. Rerun failed jobs for transient failures while the packages are still retained. If the artifacts have expired, rerun all jobs for the same tag. Never replace a public tag or overwrite mismatched published files. If source changes are necessary, verify a new commit and choose a fresh version.
