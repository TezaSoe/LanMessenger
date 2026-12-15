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
  `cancelledBySender`, `cancelledByReceiver`, `skipped`. Closed states that only a restart produces:
  `expired`, `gone`, `interrupted`, `unknown`.
- The receiver's reports change a live outgoing card; the sender's offer answer and its cancel or
  withdraw change the receiver's card. `FileTransferService` keeps `_finalStates` per transfer id, so a
  late `cancelled`, `declined`, `failed` or `completed` report cannot overwrite an earlier final state.
  The one exception is a resume: `downloading` after `cancelledByReceiver` or `failed` lifts the final
  mark, and the sender follows the download to `completed`.
- A status is accepted only from the peer that holds the offer. `OnTransferStatus` returns early for a
  live transfer reported by another node, and `UpdateStoredFromStatusAsync` compares the stored row's
  peer id before it writes anything.
- Every final state is persisted with the transfer row. `TransferStates.AfterRestart` maps `offered` to
  `gone` (offers live in memory only, so none can continue), `accepted`/`downloading` to `interrupted`
  for the receiver and `unknown` for the sender (the file may have arrived), and keeps every other
  state. `IsClosed` marks the states whose card shows no Accept, Reject, Cancel or Resume button.
- An unanswered offer expires 30 minutes after it was created (`OfferLifetime`); both sides save
  `expired` and hide the action buttons.
- Start at login on Windows: `WindowsStartupRegistrar` writes the `Run` value and mirrors the
  `StartupApproved\Run` marker. `Read().Enabled` is false when the marker disables the entry, so
  Settings shows the real state; `SetEnabled(true)` clears the marker. `StartupEntrySync` updates a
  stale path but never re-enables a disabled entry.
