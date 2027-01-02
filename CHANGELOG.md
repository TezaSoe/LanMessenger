# Changelog

All notable changes to LAN Messenger are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

**Update all computers together.** This version talks only over encrypted connections, so it cannot exchange
messages or files with 1.2.0 and older. They still appear in the list. On a computer with several user
accounts, update the app for all of them. Messages, files and settings are kept.

### Added

- **Encryption** — messages, typing notices and files travel over TLS 1.2 or 1.3. There is no switch to turn it
  off and no fall back to an unencrypted connection.
- **Each computer has its own key** — it is made at the first start and proves who the computer is. The key of
  another computer is remembered at the first contact. When another key shows up later under the same
  identity, nothing is sent or received, also after a restart, and the message says why.
- The LAN key now protects the first contact as well: somebody between two computers who does not know it
  cannot pass himself off as one of them.

### Changed

- A file can be downloaded only by the peer it was offered to, even if somebody else knows the access token.
- Different clocks no longer stop computers that use a LAN key.
- On macOS and Linux other users of the computer can no longer read the data folder.
- When the other app is closed or the network goes away during a file transfer, both cards say that the
  connection was lost instead of showing a technical error.
- **Settings** has two tabs, General and Security. The shared LAN key is now under Security; everything else
  is under General. Save, Cancel and the message after saving are below both.

### Fixed

- The reason why a message failed is still there after another conversation was opened.
- When the sender cancels a file transfer, the unfinished `.part` file is removed from the receiver's computer.
  After the receiver's own cancel it stays, because **Resume** continues with it.

## [1.2.0] - 2027-01-02

Version 1.2.0 and version 1.1.0 see each other, so the computers can be updated one after another. On a
computer with several user accounts, update the app for all of them. Messages, files and settings are kept.

### Added

- **"Alice is typing…"** — shown at the top of the conversation while a peer writes to you, and as "…"
  beside the name in the peer list. Only that somebody writes is sent, never the text, and only in a
  conversation with one recipient. Turn off your own in Settings: **Show when I'm typing**. Both computers
  need this version; with 1.1.0 everything else works as before.
- **Fold the search away** — the raised arrow button at the right of the conversation title hides the
  search row and the From/To row, so the messages get the room. It is folded at first; your choice counts
  for all peers and is kept after a restart. While a search or a date range is active, the folded arrow
  says so.
- An empty result of a search or date range says "No messages match the filter."
- **Switch user** — two user accounts on one computer can both keep the app open, on Windows, macOS and
  Linux. While the other user is in front, yours is offline and its ports are free; when you are back it
  goes online by itself. Messages to you wait until then, and a running file transfer stops and can go on
  with **Resume**. Locking the screen changes nothing. Both accounts need this version.
- **Linux:** the Automatic status turns to Idle after 5 minutes without input, as on Windows and macOS. This
  needs the GNOME desktop; on another one it stays Active.
- **macOS:** a double-click on the menu bar icon shows the window. One click opens the menu, as before.

### Changed

- **About** is as high as its text: the link to GitHub is visible at once, also after "Check now". It
  scrolls only on a screen that is too low.
- **Check now** waits up to 15 seconds instead of 5, and says in plain words when GitHub did not answer.
- **Search and dates work together** — a message is shown only when it matches both, in whatever order they
  were set. Each conversation keeps its own search and dates until they are ended with **Clear**. With
  **Use the search and the dates for all users' conversations** ticked, below the two rows, they count everywhere; it
  replaces the **All** box that stood beside the search only.
- A message that is sent or received while a search or dates hide it is announced above the message box, with
  **Show all** to clear them.
- **From/To** filter only when **Apply** is pressed, no longer while the days are being chosen. One day alone
  works too: From shows everything since that day, To everything up to it. When From is after To, a message
  below the dates says so and the view does not change.
- While a search or past dates hide new messages, the sender gets no "Read" and the unread number stays.
  **Open** in the new-message window clears the filters, so that the message is visible.

### Fixed

- **Linux:** **Open** in the new-message window did nothing while the main window was minimized or behind
  another one; GNOME only said that LAN Messenger is ready. Now the window comes to the front.
- A file offer could say "Not delivered" although the peer received it, when two things used a new
  connection to the same peer at the same moment.
- A peer that does not answer no longer holds up messages to other peers while a connection to it is tried.
- An offer that fails because the connection closed now says so instead of "A task was canceled."
- A received file that was deleted or moved while its conversation was open still offered **Show in folder**.
  The card now says "File not found" when you come back to the window.
- When the window gets lower while the newest message is on screen, the message stays there.
- A search within dates no longer misses hits when there are more than 200 newer ones.
- **Clear** beside From/To now ends the date range also when no peer is selected.

## [1.1.0] - 2026-12-27

**Update all computers at the same time.** Version 1.1.0 and version 1.0.0 do not see each other,
because the default ports changed. If you opened ports by hand in a firewall or router, open
**24700/UDP** and **24701/TCP**. Messages, files and settings of version 1.0.0 are kept.

### Added

- **Status** — a dot after each name shows Active (green), Busy (red) or Idle (yellow). Set your own in
  Settings or by clicking the dot beside your name. Automatic, the default, turns to Idle after
  5 minutes without keyboard or mouse input on the computer and back on new input. The status is only
  information: messages, popups and file offers arrive as usual.
- **Emoji picker** — the 🙂 button beside Send, with eight categories and the last 16 used emoji. A click
  inserts at the caret, the picker stays open for more, and undo works.
- **File offers survive a restart** — an offer can still be accepted, rejected or cancelled after either
  app was restarted. An interrupted download shows "Interrupted by a restart" with **Resume**.
- **Resume continues where it stopped** — finished files are not downloaded again and a partial file goes
  on, also on another day. A resume never overwrites a file that took the name in the meantime.
- **Retry for offers that did not arrive** — the card says "Not delivered" instead of being lost.
- **Offer lifetime** — Settings: 1 hour, 24 hours (default, was 30 minutes), 7 days or no limit. It is the
  time to answer an offer; an accepted transfer never expires.
- **Linux ARM64 package** — `linux-arm64`, for example for a Raspberry Pi with a 64-bit system. The automatic
  tests run on ARM64, but the app is not tested on a real device yet.
- **Start at login** — a checkbox in Settings, off by default. The app starts in the tray. No
  administrator rights are needed. On macOS the app must be in a fixed place such as `/Applications`.
- **Conversations with offline peers** — everyone you ever talked to stays in the peer list, below the
  online peers under "Offline", with the host name and the time they were last seen. Click one to read and
  search the conversation; writing is possible again when the peer is back.
- **Remove from list** — right-click an offline peer to hide it. The messages stay saved. "Hidden" at the
  end of the list shows the removed peers, and a removed peer returns by itself when it is online.
- **Renamed peers** — a conversation shows the peer's name of today, and for 7 days its title also shows the
  old one: "Robert (was Bob)".
- **Nicknames** — right-click a peer to give it a name of your own. It stays on this computer and is
  never sent.
- **Paste files, folders and screenshots** — Ctrl+V or Cmd+V attaches files at their original place,
  like drag and drop. An image on the clipboard is attached as a PNG.
- A hint in Settings when a manual peer entry seems to name the message port instead of the discovery
  port.

### Changed

- **Default ports** — discovery moved from 2425/UDP to 24700/UDP and messages and files from 2426/TCP to
  24701/TCP, because other LAN software commonly uses port 2425. Saved default ports move to the new ones
  at the first start; ports you chose yourself are kept.
- The local database gets new columns and one new table for file offers. A copy of the old database is
  saved first as `lanmessenger-backup-before-PersistTransferOffers.db` in the data folder.

### Fixed

- Files and text sent together appear in the order they were sent, files first, on both computers, also
  when the clocks differ.
- A transfer shows the same result on both sides. A decline, completion or cancel that one side missed
  while it was closed is corrected when the two see each other again.
- Cancel works on both sides and is final. While an offer waits for an answer the receiver sees only
  Accept and Reject.
- Lost and expired offers say so ("Expired", "No longer available", "Sender is offline") instead of
  starting a download that never begins.
- A source file that was moved, deleted or changed after sending is reported by name on both sides,
  instead of sending the wrong content.
- "Completed" appears only after the last file of a transfer.
- Settings shows the values in use when it is opened again. It used to show the ones from the start of
  the app, and saving wrote them back.
- The buttons in the header stay visible in a narrow window: the labels get shorter, the height stays.
- The scroll bar in Settings has its own place and no longer covers the fields.
- On macOS several emoji in a row no longer cover each other.
- "No messages yet" disappears with the first message or file of a conversation.
- An open conversation stays open when the peer goes offline.
- A message for ticked peers never goes to the open conversation instead when the ticked ones go offline.
- The macOS menu bar shows About LAN Messenger and Settings… (⌘,) instead of "About Avalonia".
- After your own cancel the card says "Cancelled by you", not "Cancelled by the sender". A cancel is no
  longer shown in red.
- The app no longer closes when a message arrives while its window is in the tray. The popup now appears
  there too, also for file offers.
- A peer whose connection dropped is found again; the check went to the wrong port.

### Known limitations

- The packages are not signed by Apple or Microsoft, so the first start needs a confirmation; see
  *Installing* in the README. macOS can ask for Local Network access again after an update.
- **No encryption in transit.** Use the app only on a network you trust and set a LAN key.
- On Linux, Automatic status stays Active, because the idle time is not available there.
- Two Windows accounts cannot use the app at the same time with the same ports. After *Switch user* the
  app of the first account keeps running and holds port 24701, so the second one shows a port error. Quit
  the app in the first account before switching; see *Troubleshooting* in the README.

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
