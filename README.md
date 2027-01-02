# LAN Messenger

[![CI](https://github.com/TezaSoe/LanMessenger/actions/workflows/ci.yml/badge.svg)](https://github.com/TezaSoe/LanMessenger/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Latest release](https://img.shields.io/github/v/release/TezaSoe/LanMessenger?label=download)](https://github.com/TezaSoe/LanMessenger/releases/latest)

A serverless messenger for your local network.
Every node is both a client and a server: peers find each other over UDP broadcast and messages,
files and folders travel directly between the machines over encrypted connections. No account, no
cloud, no configuration — start it on two machines on the same network and they see each other.

![Windows, macOS and Linux](https://img.shields.io/badge/platforms-Windows%20%7C%20macOS%20%7C%20Linux-lightgrey)

## Download

Get the newest build from **[GitHub Releases](https://github.com/TezaSoe/LanMessenger/releases/latest)**.
Each release has six packages; pick the runtime for your machine:

| Your machine | Download | What you get |
| --- | --- | --- |
| Windows x64 / ARM64 | `LanMessenger-<version>-win-x64.zip` / `-win-arm64.zip` | `LanMessenger.exe`; no .NET install needed |
| macOS Apple silicon | `LanMessenger-<version>-osx-arm64.zip` | `LAN Messenger.app` |
| macOS Intel | `LanMessenger-<version>-osx-x64.zip` | `LAN Messenger.app` |
| Linux x64 | `LanMessenger-<version>-linux-x64.tar.gz` | `LanMessenger`, a `.desktop` entry and an icon |
| Linux ARM64 (see the note) | `LanMessenger-<version>-linux-arm64.tar.gz` | `LanMessenger`, a `.desktop` entry and an icon |

**Linux ARM64 is not tested on a real device.** The automatic tests run on an ARM64 server without a
screen, so the window, the tray icon and notifications are unchecked. It needs a 64-bit system: `uname -m`
prints `aarch64`. Please report problems on
[GitHub Issues](https://github.com/TezaSoe/LanMessenger/issues).

## Installing

The packages are not signed by Microsoft or Apple, so both systems ask for a confirmation at the first
start. Download only from the Releases page above.

**Windows**

1. Unzip the package into a folder that stays, for example `C:\Apps\LanMessenger`. Do not start the app
   from inside the zip file.
2. Start `LanMessenger.exe`. If "Windows protected your PC" appears, choose **More info** → **Run anyway**.
3. When the Windows firewall asks, allow **private networks**.

**macOS**

1. Unzip the package and drag `LAN Messenger.app` to **Applications**.
2. Open the app. macOS says that it cannot check it; choose **Done**, not *Move to Trash*.
3. Open **System Settings → Privacy & Security**, scroll down to the message about LAN Messenger and
   choose **Open Anyway**. Confirm with your password or Touch ID.
4. Allow access to the **Local Network** when macOS asks. Without it peers are listed, but messages fail
   with "No route to host"; see *Troubleshooting*.

Instead of steps 2 and 3 you can remove the download mark in Terminal:

```bash
xattr -dr com.apple.quarantine "/Applications/LAN Messenger.app"
```

**Linux**

Extract the tarball, then run `./LanMessenger` or install the `.desktop` entry:

```bash
install -Dm755 LanMessenger ~/.local/bin/LanMessenger
install -Dm644 LanMessenger.desktop ~/.local/share/applications/LanMessenger.desktop
```

The first launch asks for your display name; everything else has a working default. Both machines
must be on the same subnet for discovery. If broadcast is blocked, add the peer's address by hand in
*Settings → Manual peers*.

## Upgrading from 1.1.0 to 1.2.0

The two versions see each other, so the computers can be updated one after another. Quit the app completely,
also from the tray or the menu bar, and replace it with the new one. On a computer with several user accounts,
quit it in all of them first. Messages, files and settings are kept.

## Upgrading from 1.0.0 to 1.1.0

**Update all computers at the same time:** 1.1.0 and 1.0.0 do not see each other, because the default
ports changed.

1. Quit the app completely, also from the tray or the menu bar.
2. Replace the old app (or the old folder) with the new one, in the same place.
3. Start it and confirm the first start as described above.
4. If you opened ports by hand in a firewall or router, open 24700/UDP and 24701/TCP.

Messages, settings and received files are kept. Saved default ports move to the new ones; ports you chose
yourself are kept.

## What it does

- **Peers appear by themselves.** UDP announce/reply on port 24700 with a heartbeat and expiry.
- **Messaging** with delivery states Sent → Delivered → Read, an offline outbox that retries, a
  per-message Retry, unread badges and a popup for new messages.
- **Conversations stay readable** while a peer is offline, below the online peers in the list.
- **Status and emoji.** A dot after each name shows Active, Busy or Idle, and a picker inserts emoji.
- **Files and folders in the conversation**, with progress, cancel and resume, also after a restart,
  SHA-256 verification, "Keep both" name conflicts, image thumbnails and *Show in folder*.
- **Built for the desktop:** tray icon, single instance (launching again raises the running window
  or offers *Restart*), light/dark/system theme, auto-scroll with a "New messages ↓" indicator.
- **Help → About** shows the version, build date, commit, runtime versions and data folder, and
  checks GitHub for a newer release (the app never downloads or installs updates itself).

## Before you use it

- **Encrypted, but not hidden.** Messages and files travel over TLS between the two computers. Names, host names
  and status are still announced openly on the network, and the messages on your disk are not encrypted. Set a
  **LAN key** in Settings → Security so only machines that know it can connect.
- Ports: 24700/UDP for discovery and 24701/TCP for messages and files; both can be changed in Settings. See
  [docs/network-and-security.md](docs/network-and-security.md).
- The app can only reach peers on the same network. It never routes LAN traffic through a proxy.

## Troubleshooting

### macOS: messages or files fail with "No route to host" although the peer is listed

macOS asks for permission before an app may use the local network. Discovery (UDP) keeps working
while TCP connections to peers are blocked, so the failure looks like a dead network:
`HttpRequestException: No route to host (192.168.1.18:24701)` even though `nc 192.168.1.18 24701`
from Terminal succeeds. The app reports this on the failed message, in the status bar and in the
transfer error:

> macOS blocked local network access. Enable LAN Messenger in System Settings > Privacy & Security >
> Local Network, then quit and reopen the app (a restart may be needed).

Fix: System Settings → Privacy & Security → Local Network → enable LAN Messenger, quit the app
completely (not just the window — also the menu bar icon) and start it again. macOS sometimes needs
a restart before the permission takes effect. Ad-hoc signed builds get a new signature on every
rebuild, so the permission can be asked for again after replacing the `.app`; keep the app in one
place (e.g. `/Applications`) and keep its bundle identifier (`org.lanmessenger.LanMessenger`).

### macOS: a second launch shows a Local Network prompt for "<unknown>"

The app shuts down deterministically: discovery and its BYE packet stop first, then the hub host,
then the lifetime. If the prompt still appears, it is macOS attributing a last network call to the
exiting process; allow or deny it — it does not affect the next launch. Every shutdown step is
logged at Information level in the data folder's `logs/messenger-*.log`.

### macOS: the Dock icon or Finder does not bring the window back after hiding it to the tray

A Dock or Finder click on a running app is a reopen request. Every activation event, the macOS
reopen hook and every show request are logged at Information level under the category
`LanMessenger.App.Activation`, e.g.:

```text
Activation: Reopen received.
Show: requested; visible=False, state=Normal.
Show: done; visible=True, state=Normal, active=True.
```

If the log shows nothing on a Dock click, the platform did not deliver the event; the app installs
its own `applicationShouldHandleReopen:hasVisibleWindows:` hook for that case
(`LANMESSENGER_MACOS_REOPEN_HOOK=0` disables it).

### A peer is listed but its address is unusable

Addresses are chosen per peer: link-local (169.254.x.x) and loopback entries are skipped and an
address inside one of this machine's own subnets is preferred, so a peer that advertises several
interfaces (a VPN or Tailscale utun, a disconnected adapter) is still reachable. Tunnels and
link-local addresses are also left out of our own advertisement.

### Two user accounts on one computer

Switching to another user account does not end the programs of the first one, and the ports can belong
to only one app at a time. From version 1.2.0 on, LAN Messenger follows the switch on Windows, macOS and
Linux: when another user is signed in and in front, the app of the first account goes offline and closes
its ports, and it comes back online by itself a few seconds after you return to that account. Nothing
has to be quit. Locking the screen alone changes nothing.

If a port error still appears, or the status line says that the port is used by another program or user
account:

- The other account may run version 1.1.0 or older, which keeps the port. Update it, or quit the app there
  before switching.
- On Linux the switch is read from systemd-logind. Without it, quit the app before switching.
- Two users who work at the same moment, for example on a Remote Desktop server, are not supported.

### Where are the logs and settings?

In the app data folder (shown in *Help → About*, with an *Open data folder* button):
`%LOCALAPPDATA%\LanMessenger` on Windows, `~/Library/Application Support/LanMessenger` on macOS and
`~/.local/share/LanMessenger` (or `$XDG_DATA_HOME/LanMessenger`) on Linux. Logs roll at 10 MB and
keep the newest 7 files.

## Build from source

Requires the .NET 10 SDK. The version comes from the `VERSION` file at the repository root.

```bash
dotnet build LanMessenger.slnx
dotnet test LanMessenger.slnx
dotnet run --project src/LanMessenger.App
```

Two instances on one machine (each needs its own data directory and ports):

```bash
# Linux: XDG_DATA_HOME selects the data directory
XDG_DATA_HOME=/tmp/lan-messenger-2 dotnet run --project src/LanMessenger.App
# Windows (PowerShell)
$env:LOCALAPPDATA = "$env:TEMP\lan-messenger-2"; dotnet run --project src/LanMessenger.App
```

Then set different discovery/hub ports for the second instance in Settings.

### Publish

Self-contained, single-file builds go to `artifacts/`:

```bash
build/publish.sh                 # all six runtimes in the table below
build/publish.sh linux-x64       # one runtime
VERSION=1.0.1 build/publish.sh   # override the VERSION file
```

```powershell
pwsh build/publish.ps1           # win-x64, win-arm64
```

| Runtime | Artifact | Notes |
| --- | --- | --- |
| `win-x64`, `win-arm64` | `LanMessenger-<version>-<rid>.zip` | `LanMessenger.exe`, no runtime install needed |
| `linux-x64`, `linux-arm64` | `LanMessenger-<version>-<rid>.tar.gz` | `LanMessenger`, `LanMessenger.desktop`, `lanmessenger.png` |
| `osx-x64`, `osx-arm64` | `LanMessenger-<version>-<rid>.zip` | `LAN Messenger.app` with `Info.plist` and an `.icns` icon |

macOS bundles are built only on macOS (`sips`, `iconutil`, `codesign`); elsewhere those RIDs are
zipped as plain publish output.

### Releases

Pushing a tag such as `v1.1.0` runs the full suite on Linux (x64 and ARM64), Windows and macOS, packages all six runtimes
and creates a GitHub Release with the packages attached and the matching `CHANGELOG.md` entry as its
notes. The workflow only gets `contents: write` in that last job. Do not publish the tag before the
commit is on `master`.

## Documentation

- [docs/user-guide.md](docs/user-guide.md) — first run, conversations, transfers, settings.
- [docs/architecture.md](docs/architecture.md) — components, data flow, failure modes.
- [docs/network-and-security.md](docs/network-and-security.md) — ports, discovery, LAN key, what is not encrypted.
- [docs/development.md](docs/development.md) — layout, tests, packaging and the release checklist.
- [docs/roadmap.md](docs/roadmap.md) — what is planned (edits, screen share, calls, whiteboard).
- [CHANGELOG.md](CHANGELOG.md) — release notes.
- [NOTES.md](NOTES.md) — status notes and the reasoning behind the design.

## Layout

- `src/LanMessenger.Core` — discovery, peers, hub and hub client, messaging, transfers, storage, update check.
- `src/LanMessenger.App` — Avalonia desktop UI.
- `tests/` — xUnit suites (`LanMessenger.Core.Tests`, `LanMessenger.App.Tests`).
- `build/` — publish scripts, macOS `Info.plist`, Linux `.desktop` entry, app icon.
- `docs/` — user and developer documentation.
- `legacy/` — the original WPF/.NET Framework app, kept for reference.

## License

MIT — see [LICENSE](LICENSE) and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
