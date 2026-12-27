# Development

## Layout

- `src/LanMessenger.Core` — discovery, peers, hub and hub client, messaging, transfers, storage, updates.
- `src/LanMessenger.App` — Avalonia desktop UI, view models, tray, activation hooks, About/Settings.
- `tests/LanMessenger.Core.Tests`, `tests/LanMessenger.App.Tests` — xUnit (`dotnet test LanMessenger.slnx`).
- `build/` — publish scripts, macOS `Info.plist`, Linux `.desktop` entry, icon.
- `legacy/` — the original WPF/.NET Framework app; not built by the solution.

## Build and test

```bash
dotnet build LanMessenger.slnx
dotnet test LanMessenger.slnx
```

The suite is deterministic: timers are driven by a `FakeTimeProvider` and no test waits on the wall
clock. Integration tests that need a hub reserve their ports through a fixture.

## Version and build stamp

`VERSION` at the repository root is the only place the version is written. `Directory.Build.props`
reads it into `Version`, `AssemblyVersion`, `FileVersion` and `InformationalVersion` for
`LanMessenger.App`, and a build target stamps the short commit and the UTC build date as assembly
metadata. `Services/AppInfo` reads them back, so the status line, Help → About, the "already running"
dialog and the packages all agree. `-p:Version=…` (what the publish scripts pass) still wins.

To release, do not edit any file by hand — bump `VERSION`, add the `CHANGELOG.md` entry, commit and
tag `v<version>`.

## Dependencies

Versions are pinned centrally in `Directory.Packages.props`; every SDK project keeps a committed
`packages.lock.json` and CI restores with `--locked-mode`. After changing a version run
`dotnet restore LanMessenger.slnx --force-evaluate` and commit the changed lock files.

## Packaging

```bash
build/publish.sh                 # all six RIDs into artifacts/
build/publish.sh linux-x64
VERSION=1.0.1 build/publish.sh   # override the VERSION file
pwsh build/publish.ps1           # Windows RIDs
```

Publishing must never edit the committed lock files: the scripts restore per RID with
`-p:NuGetLockFilePath=obj/publish.lock.json` and then publish with `--no-restore`. Run
`git status` afterwards and expect no changes under `src/` or `tests/`.

macOS bundles need a Mac (`sips`, `iconutil`, `codesign`); elsewhere those RIDs are zipped as plain
publish output.

## Release checklist

1. Bump `VERSION` and add the `CHANGELOG.md` section with the release date (both committed).
2. `dotnet test LanMessenger.slnx` — 0 failed, 0 skipped.
3. Merge to `master`.
4. Test the packages of the CI run on real computers.
5. `git tag v1.1.0 && git push origin v1.1.0` (with the new version).
6. CI runs the tests on Ubuntu (x64 and ARM64)/Windows/macOS, packages all six RIDs with the version in the file
   names and creates the GitHub Release with those packages and the changelog entry as notes.

## CI

`.github/workflows/ci.yml` has three jobs: `test` (three operating systems, locked restore),
`package` (six RIDs, uploaded as artifacts, tagged `contents: read`) and `release`
(`needs: package`, `contents: write`). The release job publishes on tag pushes (`v*`): it downloads
the package artifacts, checks that `dist/` contains exactly the six expected packages, extracts the
release notes from `CHANGELOG.md` and then creates the release — or updates it in place if it already
exists, re-uploading the packages with `--clobber`. On a manual `workflow_dispatch` run it does the
same steps as a dry run: nothing is published, and it writes a summary (packages and notes) to the
job's step summary.

Do not create the release by hand in the GitHub web UI: CI owns the release and its packages, and a
manually created release would be replaced by the job.
