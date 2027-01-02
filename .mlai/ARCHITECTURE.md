# Architecture

## Single instance (src/LanMessenger.Core/Instance)
- `InstanceLock` opens `instance.lock` in the app data folder with `FileShare.None`. The OS releases it
  on process exit, so a crash never leaves a blocking lock.
- `InstanceServer` / `InstanceClient` speak one newline-delimited JSON message per connection over a
  named pipe (Windows) or a Unix domain socket (macOS, Linux) named after the data folder. Commands:
  `Ping`, `Show`, `Shutdown`; replies carry ok, version and process id.
- `InstanceGuard.AcquireAsync` takes the lock, or asks the user (Show / Restart / Cancel). Restart sends
  `Shutdown` and polls until the lock and the hub port are both released (20 s default) before taking
  the lock again.
- Startup order in `App`: acquire the lock, start the IPC server, then create and show the main window.
  `ShutdownMode` is `OnExplicitShutdown` until the main window exists, so the "already running" dialog
  can be the only visible window.
- A bind failure for the message port is reported through `StartupError.Describe`, which names the port
  and points at Settings -> Message port.

## Ports and saved settings (src/LanMessenger.Core)
- Default ports live once in `DefaultPorts`: discovery UDP 24700, hub TCP 24701, plus the v1.0.0 numbers
  `LegacyDiscovery` 2425 and `LegacyHub` 2426 for migration. `AppSettings` and `MessengerOptions` use
  these constants, never literals.
- `AppSettings.SettingsVersion` (const `AppSettings.CurrentVersion` = 2) records the file format. Its
  initializer stays 0 on purpose: a JSON file without the field deserializes as 0, which marks a v1.0.0
  file that still needs the port migration. Never initialize it to the current version.
- `JsonSettingsStore.LoadAsync` migrates a file below the current version (old default ports move to the
  new ones independently; a `ManualPeers` entry naming 2425 moves too; anything else is kept), then
  stamps the current version. `SaveAsync` always writes the current version. Both paths return version 2,
  including a missing or corrupt file.

## Transfer states (src/LanMessenger.Core/Transfers/TransferStates.cs)
- Live states: `offered`, `accepted`, `downloading`, `completed`, `declined`, `failed`, `cancelled`,
  `cancelledBySender`, `cancelledByReceiver`, `skipped`, and `undelivered` (sender only: the offer never
  reached the peer, the card shows Retry). Closed states that only a restart produces:
  `expired`, `gone`, `interrupted`, `unknown`.
- The receiver's reports change a live outgoing card; the sender's offer answer and its cancel or
  withdraw change the receiver's card. `FileTransferService` keeps `_finalStates` per transfer id, so a
  late `cancelled`, `declined`, `failed` or `completed` report cannot overwrite an earlier final state.
  The one exception is a resume: `downloading` or `completed` after `cancelledByReceiver` or `failed`
  lifts the final mark, and the sender follows the download to `completed`.
- When a peer appears, `ResendOnPeerOnlineAsync` offers every transfer that is not closed again, with the
  lifetime that is left. The receiver opens a card only for an unknown id; for its own card of that sender
  it answers with the current state (from memory, or from the database for a closed card), which corrects
  a report the sender missed. A cancel that was not delivered is sent again too: the row keeps its access
  tokens until then, which is how `RestoreAsync` finds it.
- The target of every file is saved before a download starts (`SaveFileTargetsAsync`), so a resume goes on
  in the same folder. A file that took a target's name in the meantime is never overwritten.
- A status is accepted only from the peer that holds the offer. `OnTransferStatus` returns early for a
  live transfer reported by another node, and `UpdateStoredFromStatusAsync` compares the stored row's
  peer id before it writes anything.
- Every final state is persisted with the transfer row. `TransferStates.AfterRestart` maps `offered` to
  `gone` (offers live in memory only, so none can continue), `accepted`/`downloading` to `interrupted`
  for the receiver and `unknown` for the sender (the file may have arrived), and keeps every other
  state. `IsClosed` marks the states whose card shows no Accept, Reject, Cancel or Resume button.
- An unanswered offer expires after the sender's `OfferLifetime` (24 hours by default, set in Settings,
  `LifetimeSeconds` 0 = no limit), which each side counts on its own clock; both sides save
  `expired` and hide the action buttons.
- Offer persistence (new): every offer and its files are saved in one transaction before a card is
  shown, on both sides (`Transfers` table plus `TransferFiles`: relative path, size, SHA-256, access
  token, local path, last write time, completed flag; new nullable columns offer expiry, lifetime and
  receive folder on `Transfers`). `MessengerNode` backs an existing database up with `VACUUM INTO`
  (`lanmessenger-backup-before-PersistTransferOffers.db`) before applying the `PersistTransferOffers`
  migration, and `FileTransferService.RestoreAsync` puts the open offers back into memory before the
  web host starts: sender rows `offered`/`accepted`/`downloading`/`failed`/`cancelledByReceiver`/`undelivered` and
  receiver rows `offered`/`accepted`/`downloading`/`failed`/`cancelled`. A receiver row that was
  accepted or downloading becomes `failed` "Interrupted by a restart" with Resume. An offer that
  expired while the app was closed becomes `expired` at startup. Rows without offer details or file
  rows (v1.0.0) are not restored and keep the `AfterRestart` card. MainViewModel maps a row with
  `AfterRestart` only when `IChatService.IsTransferHeld` says the service does not hold it.
- Access tokens are cleared when a transfer can no longer be downloaded (`completed`, `declined`,
  `skipped`, `expired`, `gone`, `cancelledBySender`); names and local paths are kept in the local
  database and never sent to another peer.

## Peer list and offline peers (src/LanMessenger.App/ViewModels/MainViewModel.PeerList.cs)
- `Peers` holds online peers only, `OfflinePeers` and `HiddenPeers` the others. `PeerRows` is what the list
  shows: all three plus the "OFFLINE" and "Hidden (n)" captions. Change the groups, then call
  `RefreshPeerRows()`; never edit `PeerRows` directly.
- A `PeerViewModel` keeps its identity when it moves between groups, so the conversation stays open. The
  list binds to `SelectedRow`, not `SelectedPeer`: a `ListBox` reports null when its selected row moves.
- Only a peer with a saved message or transfer is listed offline (`IChatService.GetHistoryPeersAsync` at
  start, `MarkHistory` while running). There is no schema change behind it.
- `JsonKnownPeerStore` (`known-peers.json`) keeps last name, host, OS, last seen, previous name and hidden.
  `SeenAsync` is called for every heartbeat and writes only when something other than the time changed or
  the saved time is 5 minutes old.
- `Recipients` never contains an offline peer. Ticked peers that are all offline give an empty list, not
  the open conversation.

## macOS application menu
- `App.axaml` sets `NativeMenu.Menu` with About and Settings…. Avalonia appends Services, Hide, Show All and
  Quit (⌘Q) itself; do not add a Quit item.

## Start at login on Windows
- `WindowsStartupRegistrar` writes the `Run` value and mirrors the `StartupApproved\Run` marker.
  `Read().Enabled` is false when the marker disables the entry, so Settings shows the real state;
  `SetEnabled(true)` clears the marker. `StartupEntrySync` updates a stale path but never re-enables a
  disabled entry.

## Encryption and identity (src/LanMessenger.Core/Security)
- `SecureConnector` is the only way between two nodes. Client side: the `ConnectCallback` of its HTTP handler
  returns a stream that has finished TLS and `ConnectionCheck`. The address is `http://<node id>.peer.invalid`:
  plain `http` on purpose, because encryption is below it, and a name that no other handler can reach. Server
  side: Kestrel connection middleware after `UseHttps`, before the HTTP parser. It sets the `ConnectedPeer`
  feature; the hub and `ServeFileAsync` take the node id only from there.
- Never add another `HttpClient`, `http://<address>` or listener for peers, and no option that allows plain text.
- `ConnectionCheck` byte layout and `PeerRefusal` numbers are protocol. A change needs a new `Version`.
- `IdentityKey` stores PKCS#8 (`identity.key`); the certificate is made again at each start, only the hash of the
  public key (`KeyId`) counts. Windows: DPAPI for the file, and one key store entry with a fixed name per data
  folder while the app runs. macOS: loading the PKCS#12 makes a temporary keychain.
- `peer-keys.json` is not `known-peers.json`: it must never start empty by itself. Unreadable security data throws
  `SecurityDataException`, whose text goes to the user unchanged.
- A peer with another LAN key or another key gets a `PeerRefusedException` whose message is for the user.
- No clock takes part in any decision about a connection.

## Connections and typing notices
- `HubConnectionPool.GetAsync` opens connections behind one gate per peer. Only the caller that holds the
  gate may replace a connection that is not connected: outside it, that can be the one another caller is
  opening right now, and disposing it makes that caller report a delivered offer as undelivered.
- `TypingNotifier` calls the hub method `SetTyping(bool)`. The sender is the connected node id, never an
  argument. One notice per peer is on its way and a newer state replaces the waiting one. A
  `HubException` means that the peer's version has no such method: it is not asked again until its
  version changes. After any other failure no connection is opened for a notice for 30 seconds.
- `MainViewModel.Typing.cs` decides when to send (text really changed, exactly one recipient, at most
  every 3 seconds) and hides a peer's line after 5 seconds without a new notice.

## Switch user (Core/Session, Core/Hosting/MessengerNode.Session.cs)
- `SystemSessionSource` reads who is in front: the session list on Windows, the console user on macOS,
  `libsystemd` (sd-login) on Linux. `OtherUser` takes the node offline; `Own` and `Unknown` bring it back;
  `Nobody` (sign-in screen, closed Remote Desktop window) keeps the state as it is. Every failure is
  `Unknown`, so the app never goes offline by mistake. A locked screen is `Own`.
- One loop (`SessionLoopAsync`, every 2 seconds) calls `GoAwayAsync` and `ComeBackAsync`; nothing else may.
  A failed return is simply tried again at the next check, and after 5 failures `ConnectionNotice` tells the user.
- Going away: pause downloads (`failed` + Resume), BYE and close discovery, stop the web host. The services
  stay in memory. A `WebApplication` starts only once, so coming back builds a new host around the same
  service instances. `_app` stays the owner of the services until the node is disposed; `_hubHost` is the
  host that listens.
- `MessengerOptions.HubPortWait` (15 seconds in the app, zero by default) lets a starting app wait for the
  port that the other account is closing. The first attempt is the normal start.

## Windows, tray and idle time per system
- Linux: `App.ShowWindow` uses `LinuxWindowActivator` for a window that is minimized or covered. Avalonia sends
  the time of the last key press with an activation request, not that of a mouse click, and GNOME refuses old times
  with an "is ready" notification. Do not set `WindowState` or call `Activate()` before it: that sends the old time.
- macOS: Avalonia raises no `TrayIcon.Clicked`. `MenuDoubleClick` takes a menu that closes within 600 ms without a
  chosen item for a double-click.
- `GnomeIdleTime` asks `org.gnome.Mutter.IdleMonitor` through GLib, so no D-Bus package is needed. Keep
  `exit_on_close` off: GLib ends the process otherwise when the session bus closes.

## Search panel and About window
- `MainViewModel.SearchPanel.cs` holds the folded state (`AppSettings.ShowSearchPanel`, folded by default, one for all peers)
  and the mark on the folded arrow.
- A `TimelineFilter` holds the searched text and the days, joined with AND. Each peer has its own
  (`_peerFilters`); one set while `SearchAllConversations` is ticked is shared by all and replaces them (`_sharedFilter`).
  `_filter` is the one in effect. Whatever changes it or the peer calls `ReloadTimelineAsync`, the only way
  to fill the timeline; `_timelineLoad` drops the result of an outdated load.
- New items of every conversation go through `AddLiveMessage` / `AddLiveTransfer`: what the filter of that
  peer hides is kept in `_hiddenItems` until a filter shows it. `HiddenNew` is the number for the selected peer,
  announced above the message box.
- The date pickers are not bound: `MainWindow` copies them on Apply, and `RangeShown` tells it to show the days of the view model.
- `FilterHidesNewMessages`: no read receipts are sent, and `OpenConversation` (popup) clears the filters.
- Folding changes the height of the message list. `MainWindow.OnScrollChanged` pins the newest message
  when the viewport height changes and the reader was at the end.
- `AboutWindow` uses `SizeToContent="Height"`. `LimitHeightTo` is needed because Avalonia limits such a
  window by the whole screen (on macOS and Linux), not by the area without the menu bar or panels.
