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
