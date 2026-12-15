# Changelog

All notable changes to LAN Messenger are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- Settings shows a hint under Manual peers when an entry gives the message (hub) port instead of
  the discovery port; the hint never blocks Save and the entry is saved as typed.

### Changed

- **Default ports** — discovery moved from UDP 2425 to UDP 24700 and the hub from TCP 2426 to
  TCP 24701, because other LAN software commonly uses port 2425.
- Saved default ports are migrated automatically on first start: a stored port equal to the old
  default moves to the new one (discovery and hub independently, and the same for manual peer
  entries that name it). Custom ports are kept.
- **Update all computers at the same time.** v1.1.0 and v1.0.0 do not see each other with default
  settings; a mixed network needs every machine on the same version.
- If you opened the old ports by hand in a firewall or router, open `24700/udp` and `24701/tcp`
  instead.

## [1.0.0] - 2026-12-13

First public release. The version comes from `VERSION` at the repository root.

### Added

- **Discovery** — UDP broadcast announce/reply on port 2425 with a heartbeat; peers expire when
  they go quiet. Manual peers for networks that block broadcast.
- **Messaging** — one-to-one and group text, delivery states Sent → Delivered → Read, an offline
  outbox with automatic retry and per-message Retry, unread badges and message popups.
- **Files and folders** — sent and received in the conversation timeline with progress, cancel,
  resume, SHA-256 verification, safe file names, "Keep both" conflict renaming, image thumbnails
  and "Show in folder".
- **Desktop UX** — peer list sorting and refresh, light/dark/follow-system theme, tray icon,
  single instance (a second launch brings the running window forward or offers Restart),
  auto-scroll with a "New messages ↓" indicator.
- **Packaging** — self-contained single-file builds for win-x64, win-arm64, linux-x64, osx-x64
  and osx-arm64, published to GitHub Releases by CI on a `v*` tag.
- **Help > About** — version, build date, commit, .NET/Avalonia versions, data folder, repository
  link, and a manual update check against GitHub releases (plus an automatic one at most once a
  day; the app only opens the release page, it never downloads or installs an update).
- **Diagnostics** — log files in the app data folder, rolled at 10 MB and keeping the newest 7.

### Known limitations

- macOS builds are ad-hoc signed (not notarised). Gatekeeper needs right-click → Open, and the
  macOS Local Network privacy prompt must be allowed; a restart may be needed after the first
  launch. Ad-hoc signing changes the code identity on every build.
- Windows SmartScreen warns about the unsigned executable.
- **No encryption in transit.** Traffic is plain HTTP/WebSocket on the local network. Use it only
  on a network you trust and set a LAN key; there is no end-to-end encryption.
- Screen sharing, audio/video calls and the whiteboard are not implemented yet — see
  `docs/roadmap.md`.
