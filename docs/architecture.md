# LAN Messenger — architecture

## Context

There is no server. Every installation is the same process, talking to the others on the LAN. There
is no account system, no cloud service and no central registry; a node only needs a free port and
permission to use the local network.

```mermaid
flowchart LR
  A[LAN Messenger<br/>node A] -- UDP 24700 announce/reply --> B[LAN Messenger<br/>node B]
  A -- HTTP/WebSocket 24701 SignalR hub --> B
  B -- HTTP GET /transfers/... --> A
  A --- DB[(SQLite:<br/>messages, transfers, outbox)]
  B --- DB2[(SQLite)]
```

## Containers

| Component | Project | Responsibility |
| --- | --- | --- |
| Desktop UI | `LanMessenger.App` (Avalonia) | windows, view models, tray, activation/reopen, About and Settings |
| Chat service | `LanMessenger.App/…/IChatService` → `LanMessenger.Core/Hosting/MessengerNode` | one façade the UI uses; owns the node lifecycle |
| Discovery | `LanMessenger.Core/Discovery/UdpDiscoveryService` | UDP announce/reply/BYE, heartbeat, expiry |
| Peers | `LanMessenger.Core/Peers/PeerRegistry` | known peers, address selection per peer |
| Hub | `LanMessenger.Core/Hubs/LanMessengerHub` (ASP.NET Core SignalR on Kestrel) | messaging, receipts, offers, transfer signalling |
| Hub client | `LanMessenger.Core/Peers/HubConnectionPool` | outgoing connections per peer, connect timeouts |
| Messaging | `LanMessenger.Core/Messaging/MessageService` | store, outbox, retry, delivery states |
| Switch user | `LanMessenger.Core/Session`, `Hosting/MessengerNode.Session.cs` | closes the ports while another user account is in front |
| Typing notices | `LanMessenger.Core/Messaging/TypingNotifier` | tells one peer that the user writes; not stored, not retried |
| Transfers | `LanMessenger.Core/Transfers/FileTransferService` | offer/accept, streaming, resume, SHA-256, stall timeout |
| Storage | `LanMessenger.Core/Storage` (EF Core + SQLite) | messages, transfers, settings JSON |
| Updates | `LanMessenger.Core/Updates` | GitHub release check, semantic version compare |

## Data flow: a message

1. The UI calls `IChatService.SendTextAsync`.
2. `MessageService` stores the message and tries the outbox immediately.
3. For each peer it asks `HubConnectionPool` for a **connected** connection (connecting or
   reconnecting ones are not used; one caller per peer opens a new one and the others wait for it) and invokes `SendMessage`.
4. The receiver's hub stores the message (`Delivered`), raises `MessageReceived`, and only then
   sends an ACK. A message is `Read` only when the conversation is open in an active window.
5. If no connection is available the message stays `Pending`; a 10 s timer retries the outbox.

## Data flow: a file

1. The sender creates an offer (id, name, size, hash) and invokes it on the peer.
2. The receiver stores the offer and shows it in the timeline. Accept sends the transfer id back.
3. The sender streams the file from its own Kestrel endpoint; the receiver writes to a temporary
   file, verifies SHA-256 and renames it into place (conflict renaming included). Each file's planned
   target and finished flag are saved in `TransferFiles` before its download starts, so a resume
   skips finished files, keeps paths across days and re-downloads only missing ones. Quitting during
   a download keeps the persisted `downloading` snapshot and is not reported as a receiver cancel;
   after a restart the card is restored as interrupted with Resume. Database writes are queued one
   at a time on a background task, outside the download lock. The sender re-sends open offers and
   undelivered cancels when a peer appears online; an offer that cannot be delivered is saved as
   `undelivered` with its files and can be retried with the same id and a new lifetime.
   `FileOfferDto.LifetimeSeconds` carries the offer lifetime (0 = no limit, missing = older peer);
   the receiver counts it from its own receive time and stores the resulting expiry.
4. Progress is pushed over the hub. A download that receives no data for 30 s fails with "Sender did
   not respond"; a connect to the sender times out after 5 s.

## Failure modes

| Failure | Behaviour |
| --- | --- |
| Peer disappears mid-conversation | Peer expires after 15 s of silence; messages queue in the outbox and retry. Open offers and undelivered cancels are re-sent when the peer appears again. |
| Hub unreachable (firewall, macOS Local Network) | Connect fails after 5 s; the message shows the failure and offers Retry; a "No route to host" case shows the macOS permission hint. |
| Sender stalls during download | Transfer fails after 30 s of no data, never hangs. |
| Port already bound | Startup error names the port and points at Settings → message port. |
| Crash or kill | OS releases the instance lock and the sockets; on next start the outbox retries queued messages. |
| Quit while background work runs | Shutdown stops timers and discovery first, sends BYE once (1 s bound), then stops the hub host (5 s bound) and releases the lock before the app lifetime ends; a 10 s watchdog closes the app regardless. |
| Disk full / write error | The transfer fails with the error; the partial temporary file is removed. |
| GitHub unreachable during an update check | The check reports a failure; it never blocks the UI or startup. |

## Storage

SQLite via EF Core, one database in the data folder: `Messages` (with per-message state), `Transfers`
(with per-offer expiry and lifetime columns, including the `undelivered` state), `TransferFiles` (one row per offered file: relative
path, size, SHA-256, download token, local path and write time). The registry of online peers is in memory
only; `known-peers.json` keeps the last name, host, time and hidden mark of every peer seen.
File offers are saved with their files in one transaction before a card is shown, on both sides, and
put back into memory at startup before the hub accepts connections. Access tokens are cleared once
a transfer can no longer be downloaded; file names and local paths stay in the local database and
never leave the machine. Before a migration runs on an existing database, one backup copy
(`lanmessenger-backup-before-PersistTransferOffers.db`) is written with SQLite's `VACUUM INTO`.
Migrations are applied at startup.

## Single instance

`InstanceLock` holds `instance.lock` with `FileShare.None`; `InstanceServer`/`InstanceClient` speak
newline-delimited JSON over a named pipe (Windows) or Unix domain socket, with `Ping`, `Show` and
`Shutdown`. Restart sends `Shutdown` and polls until the lock and the hub port are both free.

## Version source

`VERSION` at the repository root is the single source: `Directory.Build.props` reads it into
`Version`, `AssemblyVersion`, `FileVersion` and `InformationalVersion`, and stamps the commit and
build date as assembly metadata. `AppInfo` reads them back; the status line, Help → About, the
"already running" dialog and the package file names all come from there.
