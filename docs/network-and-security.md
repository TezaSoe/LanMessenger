# Network and security

## Ports

| Port | Protocol | Purpose | Configurable |
| --- | --- | --- | --- |
| 24700 | UDP (broadcast + unicast reply) | discovery: announce, reply, heartbeat, BYE | Settings → discovery port |
| 24701 | TCP (TLS; HTTP + WebSocket inside) | SignalR hub: messages, receipts, offers, progress; file downloads | Settings → message port |

Every offered file carries its own random access token, and only the peer the offer belongs to may answer,
download or cancel it. The tokens, file names and local paths of an offer are saved in the local database so
offers survive a restart; the token is cleared as soon as the transfer can no longer be downloaded, and a
local path is never sent to another peer or written to a log. Connections are made to the peer's address on
the LAN only — the app never routes through a proxy, a relay or the internet (the only internet request is
the optional GitHub update check in Help → About).

## Encryption and identity

Each computer (more exactly: each user account) makes a key pair at its first start, `identity.key` in the data
folder. On Windows the file is encrypted for the user (DPAPI); on macOS and Linux only the user can read it.
It never leaves the computer. If the file is deleted, the next start makes a new key, and the other
computers refuse it as a changed key.

Every connection on the message port, for messages and for each file, goes through these steps before the
first message or file byte:

1. TLS 1.2 or 1.3 with the keys of both sides. Older versions and weak cipher suites are refused, and there
   is no unencrypted connection to fall back to.
2. Both sides name their node id. With a LAN key they also prove that they know it, without sending it. The
   proof covers both keys as each side sees them, so somebody in the middle, whose key is another one, fails.
3. The key is compared with the one remembered for that node id in `peer-keys.json`. At the first contact it
   is remembered. A different key ends the connection, and it stays that way after a restart.

**The first contact is the weak moment without a LAN key:** somebody who is already between the two computers
at that time is not noticed. Update and start the app for the first time on a network you trust.

Do not delete `peer-keys.json` to get rid of a problem: then every computer is a first contact again. When the
file is damaged, the app does not start and says so, instead of trusting everybody again in silence.

## Discovery

Nodes announce themselves with a UDP packet on port 24700 containing node id, display name, host name,
OS, app version, group name, hub port, their IPv4 addresses and their presence status (Active, Idle
or Busy; Automatic resolves to Active or Idle locally). Replies are unicast back to the
sender. Link-local (169.254.x.x) and tunnel addresses are excluded and an address inside one of this
machine's own subnets is preferred, so a machine with a VPN can still be reached.

Every announcement and heartbeat carries the current status. With a LAN key set, the status is
signed together with the node id and the packet timestamp (HMAC-SHA-256); an announcement with no
status, an unknown status value, or a missing or wrong signature counts as Active on the receiving
side, so a peer can never be shown as Busy or Idle without a valid report. Without a LAN key there
is no signature and the reported status travels as sent.

While the user writes in a conversation with one recipient, that peer gets a small "typing" notice over
the same connection as the messages: only on or off, at most every 3 seconds, never the text. It is not
stored, and **Settings → Show when I'm typing** turns it off.

When broadcast is blocked (guest Wi-Fi, some corporate networks) add peers under **Settings → Manual
peers**. Each entry is an address, optionally followed by that peer's discovery (UDP) port
(`192.168.1.18:24700`); the port is not the hub port, and it can normally be left out — the entry is
then probed on this machine's own discovery port. Peers reached this way are still contacted at the
hub port they announce.

A manual peer entry that names the old default `2425` is migrated with the rest of the settings;
a `2426` in an entry is not a discovery port and is left unchanged.

## The LAN key

Set the same random string on every machine (Settings → Security → LAN key). With a key set:

- only computers that know it can connect, for messages and for files;
- the first contact is protected too, see above;
- discovery packets are signed, so a computer with another key or without one is not listed;
- refused connections say why in the log, without leaking the key.

The LAN key is shared: it proves that a computer belongs to the group, not which one it is.

## What is **not** protected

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
| Linux | `24700/udp` and `24701/tcp` in the firewall, e.g. `ufw allow 24700/udp && ufw allow 24701/tcp` |
