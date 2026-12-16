# Changelog

All notable changes to LAN Messenger are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Emoji picker** — the **🙂** button beside Send opens a picker with eight categories and a
  **Recent** row of the last 16 emoji (kept in `recent-emoji.json`; a corrupt file never breaks the
  app). Emoji insert at the caret or replace the selection, stay in the draft, keep the picker open,
  and undo as one step with `Ctrl+Z`. Joined emoji, skin tones and flags are never split in previews,
  search or exports.
- **Presence status** — a status dot beside your own name and beside each peer in the peer list and
  open conversation header (Active, Idle, Busy). Click your dot to pick Automatic, Active, Idle or
  Busy; Automatic goes Idle after 5 minutes without keyboard or mouse input and back to Active on
  new input. A manual choice is never overridden by idle. Settings has a Status choice that writes
  the same setting and clears a status picked in the header; the mode survives a restart. Status is
  carried by every discovery announcement and heartbeat, and with a LAN key it is signed together
  with the node id and timestamp; missing, unknown or badly signed statuses count as Active.
- **Resumable, reliable file transfers** — a resumed download keeps the files that already finished
  (including across a restart or on a later day), checks a finished file that is still on disk and
  downloads it again if it was removed, and remembers each file's target path before the download
  starts. Quitting during a download no longer counts as a receiver cancel: the card returns as
  "Failed — Interrupted by a restart" with **Resume**. A resume never overwrites a file that took the
  name in the meantime. A decline, completion or cancel that one side missed while it was closed is
  corrected when the two see each other again. An offer that could not be delivered is saved as
  **Not delivered** with **Retry**, which sends the same offer id with a new lifetime and checks the
  source files first.
- **Configurable offer lifetime** — Settings offers 1 hour, 24 hours (default), 7 days or no limit
  for unanswered file offers; the change applies to new offers immediately. Each offer carries its
  lifetime to the receiver, which counts it from its own clock; older peers keep the previous
  `ExpiresUtc` behaviour.
- **File offers survive a restart** — offers and their files are saved in the local database (new
  `TransferFiles` table and new nullable columns on `Transfers`) and put back at startup before the
  network is joined: an unanswered offer can still be accepted or rejected, an interrupted download
  comes back as "Failed — Interrupted by a restart" with **Resume**, and an open outgoing offer
  stays cancellable and servable. An offer whose 24-hour lifetime ran out while the app was closed
  is "Expired" at startup; the lifetime is not extended by a restart.
- **Start at login** — a Settings checkbox, off by default, writes a per-user login entry (Windows
  `Run` key, macOS LaunchAgent, Linux autostart) and starts the app with `--background`: in the tray
  when the tray is on, otherwise minimized. No administrator rights. The checkbox reads the real OS
  state every time Settings opens; an entry that names an older installation is updated on startup,
  and an entry you turned off in the OS is never re-created. On macOS the app must be in a stable
  location such as `/Applications`; a translocated or temporary path is refused with a clear message.
- **Local nicknames** — right-click a peer to set or clear a nickname. It is stored in
  `nicknames.json` in the data folder, never sent over the network, and shown everywhere the peer
  name appears, with the real name kept in the peer list's second line. Sorting uses the nickname;
  the received-files folder still uses the real name.
- Settings shows a hint under Manual peers when an entry gives the message (hub) port instead of
  the discovery port; the hint never blocks Save and the entry is saved as typed.
- **Paste files, folders and screenshots** — Ctrl+V / Cmd+V attaches files and folders at their
  original paths, exactly like drag and drop: nothing is copied, renamed or moved, and two files with
  the same name from different folders both stay attached. Text that names existing paths attaches
  those files; any other text is pasted once, undo included. A clipboard image is saved as
  `Pasted image yyyy-MM-dd HHmmss.png` in the `pasted` folder of the data folder and attached; its
  PNG is deleted when the chip is removed before sending, and at startup PNGs older than 30 days that
  no saved transfer card points at are removed. Pasting a file or image never also inserts text.

### Changed

- **File offer lifetime is now 24 hours by default** (was 30 minutes) and can be changed in
  Settings. The default ports and existing offers keep their own lifetime; a restart never extends
  it. Transfer database writes are serialized off the download lock so updates never overtake each
  other or block a download.
- **Default ports** — discovery moved from UDP 2425 to UDP 24700 and the hub from TCP 2426 to
  TCP 24701, because other LAN software commonly uses port 2425.
- Saved default ports are migrated automatically on first start: a stored port equal to the old
  default moves to the new one (discovery and hub independently, and the same for manual peer
  entries that name it). Custom ports are kept.
- **Update all computers at the same time.** v1.1.0 and v1.0.0 do not see each other with default
  settings; a mixed network needs every machine on the same version.
- If you opened the old ports by hand in a firewall or router, open `24700/udp` and `24701/tcp`
  instead.

### Fixed

- Settings shows the values in use when it is opened again. It used to show the ones from the start of
  the app, and saving wrote them back.
- **Clear states for expired and lost file offers.** Accepting an offer that has lapsed, or whose
  sender went offline or no longer holds it, now says "Expired", "Sender is offline" or "No longer
  available" instead of starting a download that never begins; the state is saved on both sides and
  no action button is left on the card. An unanswered offer expires after 30 minutes and both
  computers show "Expired".
- Cards left over from an earlier session show a closed state: "No longer available" for an offer,
  "Interrupted" for an incoming transfer, "Result unknown" for an outgoing one. They offer no
  Accept, Reject, Cancel or Resume button, and a completed transfer still reads "Completed".
- A failed download that is resumed now carries the sender to "Completed" instead of leaving it at
  "Failed"; a status from any peer other than the one holding the offer is ignored.
- Start at login shows the real state when Windows Task Manager has turned the entry off, and
  enabling it in Settings clears that marker; the app never re-enables it by itself.
- Changing a nickname renames the transfer cards already in the timeline, and a nickname that
  cannot be saved is reported in the status line instead of crashing the app.
- The four header buttons stay fully visible at the minimum window width; the status line ends in an
  ellipsis and shows its full text in a tooltip, and the update notice no longer pushes the buttons
  out of the window.
- Files and the text of one Send now appear in the order they were sent — files first — on both
  computers, even when the text arrives before the offer or the two clocks differ by hours. The
  order is the same again after a restart.
- The discovery re-check sends its hello to the discovery port instead of the hub port, so a peer
  whose connection dropped is found again instead of staying missing.
- **Cancelling file transfers works on both sides.** An unanswered offer shows **Accept** and
  **Reject**, and the receiver can cancel a running download ("Cancelled" locally, "Cancelled by the
  receiver" on the sender). The sender sees a Cancel button on outgoing cards
  while offered, accepted or downloading; cancelling tells the receiver, and if the receiver cannot
  be reached the card still shows "Cancelled" and a later accept ends with "This offer is no longer
  available" instead of a generic error. A cancel is final on both sides: no later "cancelled",
  "failed", "accepted" or progress update overwrites the card, and the same label is shown after a
  reload. Resume is offered again after a failed or self-cancelled download, but not after
  "Cancelled by the sender" or "Declined".
- **A source file that moved, vanished or changed is reported, not silently served.** The offer now
  records the file's size and last write time; before serving, the sender checks both and answers
  with a machine-readable reason instead of sending the wrong bytes. Both computers then show
  "File was moved or deleted" or "File was changed after it was sent" on a failed card; a folder or
  several files names the first affected file by its relative path. The sender's local path is
  never sent. "No longer available" still means the offer itself is gone.
- An attached file that is gone when Send is pressed is named in the status line instead of being
  skipped without a word.
- A transfer status update that carries no local path no longer erases the saved path, so the
  sender's preview and a received file's "Show in folder" survive a restart.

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
