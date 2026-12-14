# Network and security

## Ports

| Port | Protocol | Purpose | Configurable |
| --- | --- | --- | --- |
| 2425 | UDP (broadcast + unicast reply) | discovery: announce, reply, heartbeat, BYE | Settings → discovery port |
| 2426 | TCP (HTTP + WebSocket) | SignalR hub: messages, receipts, offers, progress | Settings → message port |
| ephemeral | TCP | the sender's file stream endpoint, one per outgoing transfer session | no (chosen by the OS) |

Incoming file downloads are authenticated with the LAN key (when one is set) and a per-request
signature with a timestamp; the hub rejects calls the same way. Connections are made to the peer's
address on the LAN only — the app never routes through a proxy, a relay or the internet (the only
internet request is the optional GitHub update check in Help → About).

## Discovery

Nodes announce themselves with a UDP packet on port 2425 containing node id, display name, host name,
OS, app version, group name, hub port and their IPv4 addresses. Replies are unicast back to the
sender. Link-local (169.254.x.x) and tunnel addresses are excluded and an address inside one of this
machine's own subnets is preferred, so a machine with a VPN can still be reached.

When broadcast is blocked (guest Wi-Fi, some corporate networks) add peers under **Settings → Manual
peers**; they are probed directly at their hub port.

## The LAN key

Set the same random string on every machine (Settings → LAN key). With a key set:

- the hub refuses connections without a valid signature (HMAC of node id, port and timestamp);
- file downloads require the same signature;
- rejected requests say why in the log, without leaking the key.

A wrong or missing key shows up as the peer being listed but every message failing.

## What is **not** protected

- **There is no encryption in transit.** Messages, file names and file contents travel as plain
  HTTP/WebSocket bytes. Anyone able to sniff the LAN can read them.
- The LAN key authenticates, it does not encrypt.
- A received file is written with a safe name; the app never launches it. Still, treat files from
  people you do not know with the same care as any download.
- Metadata (display name, host name, OS, version) is broadcast in clear text to the whole subnet.

Use LAN Messenger only on a network you trust. On untrusted Wi-Fi (hotel, café, conference), disable
broadcast or stop the app.

## Logs

`logs/messenger-*.log` in the data folder, Information level for `LanMessenger.*` categories and
Warning for EF Core and ASP.NET request logs. Files roll at 10 MB and keep the newest 7. Logs contain
peer names, addresses and errors — not message contents or keys.

## Firewall checklist

| OS | Allow |
| --- | --- |
| Windows | `LanMessenger.exe` on private networks (the first launch prompt) |
| macOS | Local Network permission (System Settings → Privacy & Security → Local Network); inbound connections for the app |
| Linux | `2425/udp` and `2426/tcp` in the firewall, e.g. `ufw allow 2425/udp && ufw allow 2426/tcp` |
