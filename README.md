# LAN Messenger

A serverless LAN messenger in the spirit of [IP Messenger](https://ipmsg.org): every node is
both a client and a server. Peers find each other over UDP broadcast, messages travel directly
between machines over a SignalR hub hosted in each app, and nothing leaves your local network.

Built on .NET 10, ASP.NET Core SignalR, Kestrel and Avalonia (Windows, macOS, Linux).

## Features

- **Discovery** — UDP broadcast announce/reply on port 2425, peers expire when they go quiet.
- **Messaging** — 1:1 and group text, delivery/read states, offline outbox with automatic retry,
  per-message retry for failed sends.
- **Files and folders** — offer/accept, range resume, SHA-256 verification, safe file names.
- **UI** — peer list with sorting and refresh, unread badges, message popup window, transfer
  list with progress, tray icon, light/dark/follow-system theme.
- **Local data** — EF Core + SQLite with migrations; history and settings behind interfaces.

## Requirements

- .NET 10 SDK to build from source.
- UDP 2425 (discovery) and TCP 2426 (hub) reachable between machines; both are configurable in
  Settings. Allow the app through the host firewall when prompted.
- macOS: the first launch asks for local-network permission (the bundle carries
  `NSLocalNetworkUsageDescription`).

## Build and test

```bash
dotnet build Messenger.slnx
dotnet test Messenger.slnx
```

The suite is a mix of unit tests and real two-node loopback clusters; the whole run takes about
15 seconds.

## Run

```bash
dotnet run --project src/Messenger.App
```

Two instances on one machine (each needs its own data directory and ports):

```bash
# Linux: XDG_DATA_HOME selects the data directory
XDG_DATA_HOME=/tmp/lan-messenger-2 dotnet run --project src/Messenger.App
# Windows (PowerShell)
$env:LOCALAPPDATA = "$env:TEMP\lan-messenger-2"; dotnet run --project src/Messenger.App
```

Then set different discovery/hub ports for the second instance in Settings.

## Publish

Self-contained, single-file builds go to `artifacts/`:

```bash
build/publish.sh                 # win-x64, win-arm64, linux-x64, osx-x64, osx-arm64
build/publish.sh linux-x64       # one runtime
VERSION=0.2.0 build/publish.sh
```

```powershell
pwsh build/publish.ps1           # win-x64, win-arm64
```

What each package contains:

| Runtime | Artifact | Notes |
| --- | --- | --- |
| `win-x64`, `win-arm64` | `LanMessenger-<version>-<rid>.zip` | `LanMessenger.exe`, no runtime install needed |
| `linux-x64` | `LanMessenger-<version>-linux-x64.tar.gz` | `LanMessenger` binary, `LanMessenger.desktop`, `messenger.png` |
| `osx-x64`, `osx-arm64` | `Messenger-<version>-<rid>.zip` | `LAN Messenger.app` with `Info.plist` and an `.icns` icon |

macOS bundles are built only on macOS (`sips`, `iconutil`, `codesign`); elsewhere those RIDs are
zipped as plain publish output. The bundle is ad-hoc signed, so on first launch use
right-click → Open, or `xattr -dr com.apple.quarantine "/Applications/LAN Messenger.app"`.

## Troubleshooting

### macOS: messages or files fail with "No route to host" although the peer is listed

macOS asks for permission before an app may use the local network. Discovery (UDP multicast) keeps
working while TCP connections to peers are blocked, so the failure looks like a dead network:
`HttpRequestException: No route to host (192.168.1.18:2426)` even though `nc 192.168.1.18 2426`
from Terminal succeeds. The app reports this case on the failed message, in the status bar and in the
transfer error:

> macOS blocked local network access. Enable LAN Messenger in System Settings > Privacy & Security >
> Local Network, then quit and reopen the app (a restart may be needed).

Fix: System Settings → Privacy & Security → Local Network → enable LAN Messenger, quit the app
completely (not just close the window - also the menu bar icon) and start it again. macOS sometimes
needs a restart before the permission takes effect. Ad-hoc signed builds get a new signature on every
rebuild, so the permission can be asked for again after replacing the `.app`; keep the app in one
place (e.g. `/Applications`) and keep its bundle identifier (`org.lanmessenger.LanMessenger`) stable.

### macOS: Dock icon or Finder does not bring the window back after hiding it to the tray

A Dock or Finder click on a running app is a reopen request, not a second launch, so it has to be
handled by activation events. Every activation event, the macOS reopen hook and every show request are
logged at Information level to `<app data>/logs/messenger-*.log` under the category
`Messenger.App.Activation`, e.g.:

```text
Activation: Reopen received.
Show: requested; visible=False, state=Normal.
Show: done; visible=True, state=Normal, active=True.
```

If the log shows nothing on a Dock click, the platform did not deliver the event; the app installs its
own `applicationShouldHandleReopen:hasVisibleWindows:` hook for that case (`LANMESSENGER_MACOS_REOPEN_HOOK=0`
disables it). A Dock click with the app in the background still shows the window.

### A peer is listed but its address is unusable

Addresses are chosen per peer: link-local (169.254.x.x) and loopback entries are skipped and an address
inside one of this machine's own subnets is preferred, so a peer that advertises several interfaces
(a VPN or Tailscale utun, a disconnected adapter) is still reachable. Tunnels and link-local addresses
are also left out of our own advertisement in discovery. The app never sends LAN traffic through a
proxy.

## CI

`.github/workflows/ci.yml` builds and tests on Ubuntu, Windows and macOS for every push and pull
request, and packages all five runtimes on tags (`v*`) and on manual runs, uploading each package
as a workflow artifact.

## Layout

- `src/Messenger.Core` — discovery, peers, hub and hub client, messaging, transfers, storage.
- `src/Messenger.App` — Avalonia desktop UI.
- `tests/` — xUnit suites (`Messenger.Core.Tests`, `Messenger.App.Tests`).
- `build/` — publish scripts, macOS `Info.plist`, Linux `.desktop` entry, app icon.
- `legacy/` — the original WPF/.NET Framework app, kept for reference.
- `NOTES.md` — status, remaining work and the decisions behind the design.

## Status

Phases 1–6 are done (core, storage, UI) and 37 tests pass. Phase 7 — packaging and CI — is in
this tree; what is left needs real machines (tray and theme checks per desktop, cross-machine
discovery). See `NOTES.md` for the detail.
