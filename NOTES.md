# LAN Messenger — status notes

Cross-platform, serverless LAN messenger (IP Messenger style) on .NET 10. Every node hosts a
SignalR hub on Kestrel and also connects out to peers' hubs. Branch: `revive-crossplatform`.

## Status

Phases 1–7 done, 39 tests passing. Packaging and CI are in the tree; what remains needs real
machines and a release run on GitHub-hosted runners.

## Layout

- `legacy/` — the original WPF/.NET Framework 4.5.2 app, moved here unchanged for reference.
- `src/Messenger.Core` (`net10.0`) — discovery, peer registry, hub + client connections,
  messaging, file transfer, persistence, models. No UI references.
- `src/Messenger.App` (`net10.0`, Avalonia) — desktop UI, MVVM with CommunityToolkit.Mvvm.
- `tests/Messenger.Core.Tests` (xUnit) — in-process multi-node integration tests.
- `tests/Messenger.App.Tests` (Avalonia.Headless + xUnit).
- `Messenger.slnx`, `Directory.Packages.props` (central package versions), `dotnet-tools.json`.

## Done

Phase 1 — restructure and skeleton: .NET 10 projects, Avalonia shell, old code under `legacy/`.
Phase 2 — UDP discovery (`Discovery/UdpDiscoveryService.cs`, `DiscoveryPacketCodec.cs`):
HELLO / HELLO_ACK / HEARTBEAT / BYE on UDP 2425, per-interface subnet broadcast, nodeId
persisted, 35 s peer expiry, manual peer add by IP, optional HMAC with a shared LAN key.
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
  single-file builds for `win-x64`, `win-arm64`, `linux-x64`, `osx-x64`, `osx-arm64` into
  `artifacts/`; the version comes from `VERSION` (default `0.1.0`).
- macOS: `.app` bundle built on macOS only — `build/macos/Info.plist` (with
  `NSLocalNetworkUsageDescription`), `.icns` from `build/assets/messenger.png` via sips/iconutil,
  ad-hoc `codesign`, zipped with `ditto`. Elsewhere the osx RIDs are zipped as plain output.
- Linux: tar.gz with `Messenger`, `Messenger.desktop` and `messenger.png`. Windows: zip.
- `.github/workflows/ci.yml`: build + test on Ubuntu/Windows/macOS on every push and PR;
  packaging matrix for the five RIDs on `v*` tags and manual runs, each uploaded as an artifact.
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
dotnet build Messenger.slnx
dotnet test  Messenger.slnx
```

## Rollback

The original application is preserved under `legacy/` and in the git history before the
`Revive as cross-platform LAN messenger` commit; `git checkout legacy/Messenger.sln` restores
the old solution layout.

## Roadmap (not now)

- Shipped: transfers appear as items in the per-peer conversation timeline (persisted in SQLite,
  `Transfers` table), with image thumbnails and a To: recipient line. Message editing later needs
  only an `EditedUtc` column — the message model already carries a `State`.
- Edit sent messages — sender can edit own messages; peers (including offline peers via the outbox) receive the
  edit and show an 'edited' label.
- Screen share — share a screen or a window with one peer.
- Audio call — 1:1 voice call over the LAN.
- Video call — 1:1 video call (camera), later small group calls.
- Whiteboard — shared real-time drawing board in a conversation.

Notes for later: use the existing SignalR hub only for signaling (offer/answer/ICE, call invite/accept/reject/end)
and WebRTC (e.g. SIPSorcery) for media peer-to-peer on the LAN; whiteboard strokes can go over SignalR.
Each needs per-OS permissions (camera, microphone, macOS Screen Recording) and must respect the LAN key.
Keep the hub protocol versioned and the message/conversation model open for new item types (edits, call log, board).
