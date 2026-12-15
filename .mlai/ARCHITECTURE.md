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
