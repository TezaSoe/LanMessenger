# Roadmap

Nothing on this page is implemented yet. The same list lives in `NOTES.md`.

The order is the build order. Each item names what it depends on, so a dependency always has a lower
number.

1. **Edit sent messages** — the sender can edit their own messages. Peers, including offline peers
   through the outbox, receive the edit and the message shows an "edited" label.
   *Depends on: nothing new.* Editing only needs an `EditedUtc` column on the message row:
   `ChatMessage` already carries a `State`, and the outbox already replays messages to offline peers.
2. **Group chat** — create named groups, add and remove members, and hold group conversations with
   messages, receipts and file/folder transfers to every member. Groups sync between members, and
   offline members catch up through the outbox.
   *Depends on: nothing new.* This is the base for every group feature below (3, 5, 6, 8), so its data
   model — a group as a set of member node ids, the conversation keyed by group instead of peer — should
   land before any of them.
3. **Whiteboard** — a shared real-time drawing board inside a 1:1 or group conversation; strokes go over
   SignalR.
   *Depends on: 2 for the group case* (a 1:1 board can start without it). The board is a new message
   type, so it also leans on the conversation model staying open to new item types.
4. **System audio recording** — record calls and meetings held in other apps (Zoom, Teams, LINE, browser
   calls) and anything else the computer plays. It captures the output stream via loopback (so it works
   with headphones and needs no speaker) and mixes in the microphone for the user's own voice, with the
   option to capture a single app: Windows process loopback, macOS 14.2+ Core Audio process taps /
   ScreenCaptureKit audio, Linux PipeWire/PulseAudio monitor. Tracks are kept separate or mixed.
   A clear recording indicator is always shown. Recording other people needs their consent, DRM audio
   may be blocked, and a call held on a separate phone cannot be captured.
   *Depends on: nothing new* — this records other apps' audio, not our own calls.
5. **Audio call** — 1:1 first, then group calls.
   *Depends on: 2 for group calls.* The first WebRTC feature.
6. **Screen share** — 1:1 first, then sharing to a group.
   *Depends on: 2 and 5.* It reuses the call's WebRTC transport.
7. **Screen recording** — record the screen to a local file.
   *Depends on: 6*, whose capture code it reuses; it also needs the screen-recording permission.
8. **Video call** — 1:1 first, then group calls.
   *Depends on: 2 and 5.*
9. **Meeting recording** — record our own calls (video and audio) to a local file. Every participant sees
   a visible "Recording" indicator and is told when recording starts and stops.
   *Depends on: 4, 7 and 8* — 4 for the audio capture and mixing, 7 for the file and permission work,
   8 for the call to record.

## Notes for whoever builds these

- Use the existing SignalR hub **only for signalling** (offer/answer/ICE, invite/accept/reject/end) and
  WebRTC (for example SIPSorcery) for media peer-to-peer on the LAN. Whiteboard strokes can go over
  SignalR directly.
- Group calls use an adaptive topology with **no separate server**. Members advertise their capability
  (wired/Wi-Fi, upload bandwidth, CPU, on battery) in heartbeats; small calls of 2-3 people use a mesh;
  larger calls elect the best member as SFU/relay ("host-as-SFU"); very large calls split the load
  across 2-3 elected relays that connect to each other (cascaded SFU). Audio may stay mesh while
  video/screen go through relays. The relay is re-elected and migrated without dropping the call when it
  leaves or is overloaded. Phase 1 is mesh + single host-as-SFU + migration; phase 2 is capability
  scoring, automatic switching and cascaded relays.
- Each item needs its per-OS permissions: camera, microphone, and Screen Recording on macOS. All of them
  must respect the LAN key, and traffic must stay on the local network.
- Keep the hub protocol versioned and the conversation model open for new item types (edits, groups,
  call log, board, recordings) so the timeline can render them without a schema rewrite.
