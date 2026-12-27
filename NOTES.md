# LAN Messenger — status notes

Cross-platform, serverless LAN messenger on .NET 10. Every node hosts a
SignalR hub on Kestrel and also connects out to peers' hubs. Branch: `revive-crossplatform`.

## Status

Phases 1–7 done, 39 tests passing. Packaging and CI are in the tree; what remains needs real
machines and a release run on GitHub-hosted runners.

## Layout

- `legacy/` — the original WPF/.NET Framework 4.5.2 app, moved here unchanged for reference.
- `src/LanMessenger.Core` (`net10.0`) — discovery, peer registry, hub + client connections,
  messaging, file transfer, persistence, models. No UI references.
- `src/LanMessenger.App` (`net10.0`, Avalonia) — desktop UI, MVVM with CommunityToolkit.Mvvm.
- `tests/LanMessenger.Core.Tests` (xUnit) — in-process multi-node integration tests.
- `tests/LanMessenger.App.Tests` (Avalonia.Headless + xUnit).
- `LanMessenger.slnx`, `Directory.Packages.props` (central package versions), `dotnet-tools.json`.

## Done

Phase 1 — restructure and skeleton: .NET 10 projects, Avalonia shell, old code under `legacy/`.
Phase 2 — UDP discovery (`Discovery/UdpDiscoveryService.cs`, `DiscoveryPacketCodec.cs`):
HELLO / HELLO_ACK / HEARTBEAT / BYE on UDP 24700, per-interface subnet broadcast, nodeId
persisted, 15 s peer expiry, manual peer add by IP, optional HMAC with a shared LAN key.
Phase 3 — messaging (`Messaging/MessageService.cs`): 1:1 and multi-recipient, per-peer delivery,
ACK, offline outbox with retry, duplicate-delivery guard for in-flight sends.
Phase 4 — file transfer (`Transfers/FileTransferService.cs`): offer over SignalR, explicit
accept/reject, streamed HTTP GET on the sender's Kestrel (`/files/...`), progress, cancel,
resume via Range, SHA-256 verification, relative paths for folders, path-traversal and
Windows-invalid name sanitising, 30 min offer expiry, single-use tokens.
Phase 5 — persistence (`Storage/`, `AppSettings.cs`): chat history in SQLite through EF Core with
an initial migration (`Storage/Migrations/`), settings in JSON, both behind `IMessageStore` /
`ISettingsStore` so export/import, an outbox table or DB encryption can be added later.
Phase 6 — Avalonia UI: peer list with sorting (Name / Host / OS / Unread, direction toggle) and a
Refresh action that re-asks the LAN, compose with multi-select recipients and drag & drop
files/folders, per-message Retry on failed outgoing messages, received-message popup window,
transfer list with progress, cancel and resume, settings window
(user name, group, ports, download folder, shared LAN key), tray icon with minimize-to-tray,
light/dark/follow-system theme, About window, empty states for peers and conversations.
Cross-cutting: `TimeProvider` injected for heartbeat, peer expiry, offer timeout and outbox retry;
rolling file logger; 39 tests green.

Reliability fix: `HubConnectionPool` only hands out connections in the `Connected` state; a
connecting or reconnecting connection is dropped and replaced, because invoking on one throws
`InvalidOperationException` (found while adding per-message retry). `IPeerConnection` abstracts
the SignalR client, so `HubConnectionPoolTests` proves this with fake connections and no network.

Phase 7 — packaging and CI (done in this tree):
- `build/publish.sh` (bash) and `build/publish.ps1` (PowerShell) publish self-contained
  single-file builds for `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`,
  `osx-arm64` into
  `artifacts/`; the version comes from `VERSION` (default `0.1.0`).
- macOS: `.app` bundle built on macOS only — `build/macos/Info.plist` (with
  `NSLocalNetworkUsageDescription`), `.icns` from `build/assets/messenger.png` via sips/iconutil,
  ad-hoc `codesign`, zipped with `ditto`. Elsewhere the osx RIDs are zipped as plain output.
- Linux: tar.gz with `LanMessenger`, `LanMessenger.desktop` and `lanmessenger.png`. Windows: zip.
- `.github/workflows/ci.yml`: build + test on Ubuntu (x64 and ARM64)/Windows/macOS on every push and PR;
  packaging matrix for the six RIDs on `v*` tags and manual runs, each uploaded as an artifact.
- `README.md`: requirements, ports, run, two instances locally, publishing and Gatekeeper notes.

## Remaining

Phase 6 — manual checks that need real machines:
- Verify tray behaviour and theme switching on Windows, Linux (X11/Wayland, GNOME/KDE) and macOS;
  the app must stay usable where no tray exists.
- macOS: first-run local-network prompt (`NSLocalNetworkUsageDescription` is in the bundle).
- Manual cross-machine checks: broadcast discovery on real LANs, firewall prompts, two instances
  on one host.

Phase 7 — before a real release:
- Run the packaging workflow on GitHub-hosted runners once (macOS bundling and Windows zip
  cannot be verified from this Linux container).
- Notarisation and paid signing identities for macOS/Windows (ad-hoc signature only today).
- AppImage for Linux is optional and not built.

## Build and test

```
dotnet build LanMessenger.slnx
dotnet test  LanMessenger.slnx
```

## Rollback

The original application is preserved under `legacy/` and in the git history before the
`Revive as cross-platform LAN messenger` commit; `git checkout legacy/Messenger.sln` restores
the old solution layout.

## Roadmap (not now)

Numbered in the order it should be built. Each item names what it depends on; nothing here is
implemented yet.

1. Edit sent messages — the sender can edit their own messages; peers, including offline peers via the
   outbox, receive the edit and the message shows an 'edited' label. Depends on: nothing new.
2. Group chat — create named groups, add and remove members, group conversations with messages, receipts
   and file/folder transfers to all members; groups sync between members and offline members catch up via
   the outbox. Depends on: nothing new. Base for every group feature below (3, 5, 6, 8).
3. Whiteboard — a shared real-time drawing board in a 1:1 or group conversation, strokes over SignalR.
   Depends on: 2 for the group case; 1:1 can start without it.
4. System audio recording — record calls and meetings held in other apps (including browser
   calls) and anything the computer plays: capture the output stream via loopback (works with headphones,
   no speaker needed) and mix in the microphone for the user's own voice; optionally capture a single app
   (Windows process loopback, macOS 14.2+ Core Audio process taps / ScreenCaptureKit audio, Linux
   PipeWire/PulseAudio monitor). Separate or mixed tracks; clear recording indicator. Recording other
   people needs their consent, DRM audio may be blocked, and a call on a separate phone cannot be
   captured. Depends on: nothing new.
5. Audio call — 1:1 first, then group calls. The first WebRTC feature. Depends on: 2 for group calls.
6. Screen share — 1:1 first, then share to a group. Depends on: 2 and 5.
7. Screen recording — record the screen to a local file; reuses 6's capture code and needs the
   screen-recording permission. Depends on: 6.
8. Video call — 1:1 first, then group calls. Depends on: 2 and 5.
9. Meeting recording — record our own calls (video and audio) locally; every participant sees a visible
   "Recording" indicator and is told when it starts and stops. Depends on: 4, 7 and 8.

Notes for later:

- The SignalR hub is used only for signaling (offer/answer/ICE, invite/accept/reject/end); WebRTC (e.g.
  SIPSorcery) carries media peer-to-peer on the LAN. Whiteboard strokes go over SignalR.
- Group calls use an adaptive topology with no separate server: members advertise their capability
  (wired/Wi-Fi, upload bandwidth, CPU, on battery) in heartbeats; small calls (2-3 people) use a mesh;
  larger calls elect the best member as SFU/relay ("host-as-SFU"); very large calls split the load across
  2-3 elected relays that connect to each other (cascaded SFU). Audio may stay mesh while video/screen go
  through relays. Re-elect and migrate the relay without dropping the call when it leaves or is
  overloaded. Phase 1: mesh + single host-as-SFU + migration; phase 2: capability scoring, automatic
  switching and cascaded relays.
- Each item needs its per-OS permissions (camera, microphone, macOS Screen Recording), must respect the
  LAN key, and traffic must stay on the local network.
- Keep the hub protocol versioned and the conversation model open for new item types (edits, groups,
  call log, board, recordings) so the timeline renders them without a schema rewrite.

The same list, with the reasoning, is in `docs/roadmap.md`.
