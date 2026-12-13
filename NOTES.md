# LAN Messenger — status notes

Cross-platform, serverless LAN messenger (IP Messenger style) on .NET 10. Every node hosts a
SignalR hub on Kestrel and also connects out to peers' hubs. Branch: `revive-crossplatform`.

## Status

Phases 1–5 done, 36 tests passing. Next: Phase 6 full UI, Phase 7 packaging + CI.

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
Phase 6 (partial) — Avalonia UI: peer list, compose with multi-select recipients and drag & drop
files/folders, received-message popup window, transfer list with progress, cancel and resume,
settings window
(user name, group, ports, download folder, shared LAN key), tray icon with minimize-to-tray,
light/dark/follow-system theme, About window.
Cross-cutting: `TimeProvider` injected for heartbeat, peer expiry, offer timeout and outbox retry;
rolling file logger; 36 tests green.

## Remaining

Phase 6 — full UI:
- Verify tray behaviour and theme switching on Windows, Linux (X11/Wayland, GNOME/KDE) and macOS;
  the app must stay usable where no tray exists.
- Peer list: sorting is not implemented (the spec asks for sortable columns), and the peer
  list has no explicit refresh action beyond manual "add peer by IP".
- Failed messages can only be retried queue-wide ("Retry queue"), not per message.
- macOS: `NSLocalNetworkUsageDescription` and first-run prompts; Wayland has no broadcast
  dependency work beyond manual peer add.
- Manual cross-machine checks: broadcast discovery on real LANs, firewall prompts, two instances
  on one host.

Phase 7 — packaging and CI:
- `build/publish.sh` + `publish.ps1` for self-contained single-file publishes per RID:
  `win-x64`, `win-arm64`, `linux-x64`, `osx-x64`, `osx-arm64`.
- macOS `.app` bundle with `Info.plist` (`NSLocalNetworkUsageDescription`), icon from
  `legacy/Messenger/Main.ico`, ad-hoc codesign, zip; document Gatekeeper first-run steps.
- Linux tar.gz with `.desktop` file and icon (AppImage optional); Windows zip.
- GitHub Actions workflow: build + test on ubuntu, windows, macos, upload the five artifacts.
- `README.md`: how it works, ports (UDP 2425, TCP 2426), firewall setup per OS, running two
  instances locally, opening the unsigned macOS app.

## Build and test

```
dotnet build Messenger.slnx
dotnet test  Messenger.slnx
```

## Rollback

The original application is preserved under `legacy/` and in the git history before the
`Revive as cross-platform LAN messenger` commit; `git checkout legacy/Messenger.sln` restores
the old solution layout.
