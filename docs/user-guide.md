# LAN Messenger — user guide

## First run

Start the app. It asks for your display name (the Windows/macOS user name by default) and immediately
starts announcing itself on the local network. Every other machine on the same subnet running LAN
LAN Messenger appears in the peer list within a few seconds; a peer disappears after about 15 seconds of
silence.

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

If the peer is offline the message stays in the outbox and is retried every 10 seconds; a failed
message offers **Retry**.

New messages appear as items in the timeline; the view follows them when you are at the bottom and
otherwise shows a **New messages ↓** indicator. Opening a conversation starts at the newest item.

## Nicknames

Right-click a peer and choose **Set nickname…** to give it a name of your own; **Clear nickname**
removes it. The text is trimmed and may be up to 64 characters; an empty name clears it. A nickname
is stored only on this computer, in `nicknames.json` beside `settings.json`, and it is never sent to
the peer or to anyone else.

Everywhere the peer name appears — the peer list, conversation title, To line, messages, transfer
cards, popups and the status line — the nickname is shown. The peer list keeps the real name in its
second line, and names are sorted by what you see. The received-files folder still uses the peer's
real name, so an existing folder and its files do not move.

## Files and folders

Drag files or folders onto the conversation, or use the attach button. The receiver sees an offer
with the name and size and can accept or reject it. Before accepting, only **Accept** and **Reject**
are shown; **Cancel** appears while the receiver is connecting or downloading. The sender sees
**Cancel** while the offer is waiting, accepted or downloading, and can pull it back: the receiver's
card then reads "Cancelled by the sender". A receiver cancel shows "Cancelled" locally and
"Cancelled by the receiver" on the sender. Cancelling an offer that was never accepted is the same
as rejecting it. A cancelled or failed download can be **Resumed** from the card — unless the sender
pulled the offer back or it was declined. Every final state is saved, so the same label is shown
after a restart, and a later stale update cannot change it. Received files are verified with SHA-256
before they are reported as complete.

- If a file of the same name exists, the receiver can **Keep both**; the new file is renamed
  (`report.pdf` → `report (2).pdf`) and the card shows the real saved name.
- Images show a thumbnail on both sides. The picture is read into memory once and the file is never
  held open, so the received image can be moved, renamed or deleted while the app runs.
- **Show in folder** reveals the saved file. The app never launches received files itself.

## Settings

| Setting | What it does |
| --- | --- |
| Display name | The name peers see. |
| Download folder | Where accepted files are saved. |
| Hub port / discovery port | Defaults 24701/TCP and 24700/UDP. Both instances on one machine need different values. |
| LAN key | Shared secret. When set, only peers that know it can connect and fetch files. |
| Manual peers | Addresses to probe when broadcast is blocked. An optional port after the address (`192.168.1.18:24700`) is that peer's discovery (UDP) port, not its hub port; normally leave it out. If you give a peer its message port by mistake, Settings shows a hint under the box and still saves the entry as typed. |
| Show message popups / minimize to tray | Desktop behaviour. |
| Start at login | Off by default. Adds a per-user login entry (Windows Run key, macOS LaunchAgent, Linux autostart) and starts the app with `--background`: in the tray when the tray is on, otherwise minimized. No administrator rights. The checkbox shows the real OS state each time Settings opens. On macOS the app must first be moved to the Applications folder. |
| Check for updates automatically | At most one GitHub request per day; the app only links to the release page. |

## Single instance

Starting LAN Messenger again brings the window of the running instance forward, or asks whether to
**Restart** it. The lock is held by the OS, so a crash never blocks the next launch.

## Updates

**Help → About** can check GitHub on demand and shows the result ("Version 1.1.0 is available", "You
have the newest version" or the error). When an automatic check finds a newer release, the status
line shows *Update available: x.y.z*. The app never downloads or installs anything: **Open release
page** opens the browser.
