# Conventions

## Project scope
- This repo is ONLY a cross-platform LAN messenger (C# / .NET 10, ASP.NET Core SignalR,
  Kestrel, UDP discovery, Avalonia UI, EF Core + SQLite, xUnit).
- Do not do web research for tasks that can be answered from the repo
  (git, build, test, code changes).

## Dependencies and CI
- NuGet versions are pinned centrally in Directory.Packages.props; Directory.Build.props sets
  `<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>`, so every SDK project keeps a
  committed packages.lock.json (legacy/Messenger, packages.config, is excluded).
- After changing a package version, regenerate the locks with
  `dotnet restore LanMessenger.slnx --force-evaluate` (a plain restore says "up to date" and writes
  nothing) and commit the changed lock files with the version change.
- CI restores with `dotnet restore LanMessenger.slnx --locked-mode` in both the test and package jobs,
  so an uncommitted dependency change fails the build instead of drifting.
- Publishing (`build/publish.sh`, `build/publish.ps1`) must never edit the committed lock files: a RID
  restore expands them with per-RID sections. The scripts restore per RID with
  `-p:NuGetLockFilePath=obj/publish.lock.json` and then `dotnet publish ... --no-restore`; run
  `git status` after a publish and expect no changes under src/ or tests/.

## Database migrations
- From v1.0.0 on, never delete or regenerate the InitialCreate migration. Every schema change is a new
  migration (dotnet ef migrations add <Name>). Regenerating changes the migration id, and existing
  databases then fail with "table already exists".

## Guards (added after a mistake repeated)
- Before finishing, stop the servers and background commands you started; long-lived work goes in a job or the preview.
- Report a test, build or fix as passing only after running it in the same task; quote the command and its result.
