# LAN Messenger — user guide

## First run

Start the app. It asks for your display name (the Windows/macOS user name by default) and immediately
starts announcing itself on the local network. Every other machine on the same subnet running
LAN Messenger appears in the peer list within a few seconds; a peer counts as offline after about
15 seconds of silence.

The settings, the SQLite database with messages and transfers, and the logs all live in the data
folder shown in **Help → About**:

| OS | Folder |
| --- | --- |
| Windows | `%LOCALAPPDATA%\LanMessenger` |
| macOS | `~/Library/Application Support/LanMessenger` |
| Linux | `~/.local/share/LanMessenger` (or `$XDG_DATA_HOME/LanMessenger`) |

## Conversations

Click a peer to open its conversation. Type, then `Enter` to send (`Shift+Enter` for a new line).

Every message shows its state:

- **Sent** — stored in our outbox.
- **Delivered** — the receiver's app has stored it.
- **Read** — the receiver has that conversation open in an active window.

If a message cannot be delivered it stays in the outbox and is retried every 10 seconds; a failed
message offers **Retry**.

New messages appear as items in the timeline; the view follows them when you are at the bottom and
otherwise shows a **New messages ↓** indicator. Opening a conversation starts at the newest item.

The search row and the From/To row under the conversation title can be folded away with the raised arrow
button at the right of the title: it points down when open and to the right when folded. It is folded at
first; your choice is the same for every peer and is kept after a restart. Folding does not end a search
or a date range; the arrow then says "Search active", "Date filter active" or "Search and date filter
active".

Type a text and press **Search**. Choose From, To or both and press **Apply**: From alone shows everything
since that day, To alone everything up to and including it. With a search and dates, only messages that
match the text **and** lie within the dates are shown. Each row has its own **Clear**.

The search and the dates belong to the open conversation: another peer has its own, and yours are still
there when you come back. Tick **Use the search and the dates for all users' conversations** below the two
rows before you press **Search** or **Apply** to use them everywhere: Search then lists the matches of all
of them, and opening a peer shows those of that peer.

When you send or receive a message that does not match, a line above the message box says that it is
hidden, and it is still there when you come back from another peer; **Show all** clears the search and the
dates. While a filter hides new messages, the sender does
not get "Read". **Open** in the new-message window clears the filters too.

The **🙂** button beside **Send** opens an emoji picker grouped into Smileys, Gestures, Hearts,
Animals, Food, Activities, Objects and Symbols, with a **Recent** row of the last 16 used emoji.
Clicking an emoji inserts it at the caret or replaces the selection, keeps the rest of the draft, and
leaves the picker open; `Ctrl+Z` undoes the insertion in one step. Joined emoji such as families,
skin tones and flags are kept whole in previews, search and exports. The recent list is stored in
`recent-emoji.json` in the data folder; a corrupt file starts the list empty without affecting the
app.

## Offline peers

Everyone you have a message or file with stays in the peer list. Peers that are not on the LAN are below
the online ones under **OFFLINE**, with their host name and when they were last seen. A peer you never
talked to leaves the list when it goes offline.

Click an offline peer to read its conversation. Search, the From/To range and export work as usual. The
message box says "Bob is offline" and nothing can be sent until the peer is back; it then moves up by
itself, and an open conversation stays open. If you ticked several peers, a message goes only to those
that are online, and the To line names the others.

**Remove from list…** in the right-click menu of an offline peer hides it after a question. Nothing is
deleted. **Hidden (n) ▸** at the end of the list shows the removed peers: click one to read its
conversation, or right-click it and choose **Show in list**. A removed peer returns by itself when it is
online again.

When a peer changes its name, the whole conversation shows the new one, and for 7 days the title also
shows the old one, for example "Robert (was Bob)". A nickname you set is always shown as it is. After a
new installation of the system, or when its data folder was deleted, a computer counts as a new peer, so
the same name can be in the list twice; the host name and the time help to tell them apart.

The names, hosts and times are stored only on this computer, in `known-peers.json` in the data folder.
If that file is missing or damaged, the list is built again from the saved messages.

## Presence

Your own status is the coloured dot beside your name at the top left: green **Active**, yellow
**Idle**, red **Busy**. Click it to pick **Automatic**, **Active**, **Idle** or **Busy**; the peer
list and the open conversation header show the same dot for each peer. **Automatic** is Active and
switches to Idle after 5 minutes without keyboard or mouse input on the computer, returning to
Active within a few seconds of new input (on a Linux desktop other than GNOME it stays Active).
A manually picked status is never overridden by the idle timer. The choice in **Settings → Status**
stores the same setting, clears a status picked in the header, and survives a restart.

## Typing

While a peer writes to you, the line under the conversation title shows "Alice is typing…", and "…"
stands beside the name in the peer list. It goes away when the message arrives, when the peer
empties the box or changes to another conversation, and otherwise after a few seconds without typing.

Peers see the same about you, but only in a conversation with one recipient: with several nobody is
told. Clicking into the box or selecting text does not count as typing, and the text itself is not
sent before you press Send. To stop telling others, clear **Settings → Show when I'm typing**; you
still see when they write. Both computers need version 1.2.0 or later.

## Several users on one computer

When you switch to another user account without signing out, your app stays open but goes offline as
soon as the other user has signed in, because only one app at a time can use the ports of the computer.
Your peers see you as offline, their messages wait, and a running file transfer stops. When you come back,
the app is online again after a few seconds and the messages arrive; press **Resume** on a transfer that
stopped. Locking the screen, or a sign-in screen without another user, changes nothing.

## Nicknames

Right-click a peer and choose **Set nickname…** to give it a name of your own; **Clear nickname**
removes it. The text is trimmed and may be up to 64 characters; an empty name clears it. A nickname
is stored only on this computer, in `nicknames.json` beside `settings.json`, and it is never sent to
the peer or to anyone else.

Everywhere the peer name appears — the peer list, conversation title, To line, messages, transfer
cards, popups and the status line — the nickname is shown. The peer list keeps the real name in its
second line, and names are sorted by what you see. The received-files folder still uses the peer's
real name, so an existing folder and its files do not move.

If `nicknames.json` cannot be written (read-only folder, full disk), the status line says
"Could not save the nickname: …" and the previous name stays in place; the app keeps running.

## Files and folders

Drag files or folders onto the conversation, or use the attach button. The receiver sees an offer
with the name and size and can accept or reject it. Before accepting, only **Accept** and **Reject**
are shown; **Cancel** appears while the receiver is connecting or downloading. The sender sees
**Cancel** while the offer is waiting, accepted or downloading, and can pull it back: the receiver's
card then reads "Cancelled by the sender". A receiver cancel shows "Cancelled" locally and
"Cancelled by the receiver" on the sender. An offer that is still waiting for an answer has only
**Accept** and **Reject**; the receiver cannot cancel it. A cancelled or failed download can be **Resumed** from the card — unless the sender
pulled the offer back, it was declined, or the offer is older than 24 hours. Accepting an offer that
has lapsed, or whose sender is offline, keeps the offer on screen instead of turning it into a
failure: the card says "Expired", "No longer available" or "Sender is offline" and no action button
is shown. Every final state is saved, so the same label is shown after a restart, and a later stale
update cannot change it. Offers survive a restart: an unanswered offer can still be accepted or
rejected afterwards, a download that was interrupted comes back as "Failed — Interrupted by a
restart" with **Resume**, and an open offer the sender can still serve stays on its card. The
lifetime is not extended by a restart; an offer whose lifetime passed while the app was closed is
"Expired" at startup. The receiver counts an offer's lifetime from its own clock, so a clock that
differs from the sender's does not expire an offer early. A resumed download skips files that already
finished, keeps their saved destination path even on another day, and downloads a finished file
again only if it was removed from disk. Quitting during a download does not cancel it for the
sender; on the next start the card reads "Failed — Interrupted by a restart" and offers **Resume**. Received files are verified with SHA-256 before they are reported as
complete.

A restored offer keeps the buttons it had. After a restart, a card that was still waiting for an
answer shows **Accept** and **Reject**, and accepting it downloads the file as usual, until its 24
hours are gone; an offer the sender made still shows **Offered** and **Cancel**. Only a card the app
cannot restore — saved by version 1.0.0, or without the file information an offer needs — reads
"No longer available" if it was waiting for an answer, and "Interrupted" (incoming) or "Result
unknown" (outgoing) if it was connecting or downloading. Those cards have no action buttons; the
sender can offer the file again from the message it was attached to. An offer that never reached
the peer is saved as "Not delivered" on the sender with **Retry**, which re-sends the same offer with
a fresh lifetime after checking the source files. If one side was closed when the other declined,
finished or cancelled a transfer, both cards are brought in step when the two see each other again.

- If a file of the same name exists, the receiver can **Keep both**; the new file is renamed
  (`report.pdf` → `report (2).pdf`) and the card shows the real saved name.
- Images show a thumbnail on both sides. The picture is read into memory once and the file is never
  held open, so the received image can be moved, renamed or deleted while the app runs.
- **Show in folder** reveals the saved file. The app never launches received files itself.

### Pasting

⌘V / Ctrl+V follows a fixed order: files on the clipboard first, then any non-empty text, then an
image. Text copied from a spreadsheet often sits next to a picture, and that text is pasted as a
message, never as the picture.

- **Files and folders** are attached at their original path, exactly as if you had dragged them in.
  Nothing is copied, renamed or moved, so a later edit to the file is what gets sent. Two files with
  the same name from different folders stay two separate attachments.
- **Text** that is a list of existing paths (one per line, quotes allowed) attaches those files and
  folders; any other text is inserted into the message box once, and Ctrl+Z undoes it.
- **A clipboard image** is saved as `Pasted image 2026-12-15 143210.png` in the `pasted` folder of the
  data folder and attached like a file. A second image pasted in the same second gets `(2)` in its
  name; an existing file is never overwritten. If the image cannot be read or saved, the status line
  says so and the message box stays as it was.

A pasted image is yours only until you send it: removing its chip deletes that PNG. At startup the
app deletes PNGs in the `pasted` folder that are more than 30 days old and that no saved transfer
card points at. Nothing outside that folder is ever touched.

### If the source file moves or changes

When you offer a file, the app remembers its size and last write time. Before each part of the
download is served, the file is checked again:

- **File was moved or deleted** — the file is gone at the sender's end.
- **File was changed after it was sent** — the file's content or size changed since the offer.

Both computers show the same sentence on the card, and the card is closed like any other failed
transfer. For a folder or several files, the first affected file is named by its relative path, for
example `Album/first.txt: File was moved or deleted`. "No longer available" still means the offer
itself is gone, which is a different thing.

Only that reason is sent over the network; the sender's own folder path never leaves the sender. If
an attached file is already gone when you press Send, the status line names it instead of quietly
sending the offer without it.

## Settings

Settings has two tabs, **General** and **Security**. **Save** stores the changes of both.

### General

| Setting | What it does |
| --- | --- |
| Display name | The name peers see. |
| Download folder | Where accepted files are saved. |
| Hub port / discovery port | Defaults 24701/TCP and 24700/UDP. Both instances on one machine need different values. |
| Status | Automatic (default, Idle after 5 minutes without input), Active, Idle or Busy. Writes the same setting as the header dot and clears a status picked there; saved across restarts. |
| Manual peers | Addresses to probe when broadcast is blocked. An optional port after the address (`192.168.1.18:24700`) is that peer's discovery (UDP) port, not its hub port; normally leave it out. If you give a peer its message port by mistake, Settings shows a hint under the box and still saves the entry as typed. |
| Show message popups / minimize to tray | Desktop behaviour. |
| Show when I'm typing | On by default. In a conversation with one recipient, that peer sees that you are writing, but not the text. Off: nobody is told. |
| Cancel unanswered file offers after | 1 hour, 24 hours (default), 7 days or no limit. Applies to new offers at once without a restart. The receiver counts the lifetime from when it receives the offer. |
| Start at login | Off by default. Adds a per-user login entry (Windows Run key, macOS LaunchAgent, Linux autostart) and starts the app with `--background`: in the tray when the tray is on, otherwise minimized. No administrator rights. The checkbox shows the real OS state each time Settings opens, including an entry turned off in Task Manager's Startup tab on Windows: show it as off and turn it on only when you tick the box here. On macOS the app must first be moved to the Applications folder. |
| Check for updates automatically | At most one GitHub request per day; the app only links to the release page. |

### Security

| Setting | What it does |
| --- | --- |
| LAN key | Shared secret. When set, only peers that know it can connect and fetch files, and discovery status reports are signed. |

## Single instance

Starting LAN Messenger again brings the window of the running instance forward, or asks whether to
**Restart** it. The lock is held by the OS, so a crash never blocks the next launch.

## Updates

**Help → About** can check GitHub on demand and shows the result ("Version 1.1.0 is available", "You
have the newest version" or the error). When an automatic check finds a newer release, the status
line shows *Update available: x.y.z*. The app never downloads or installs anything: **Open release
page** opens the browser.
