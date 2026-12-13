# Roadmap

Nothing on this page is implemented yet. The same list lives in `NOTES.md`.

1. **Edit sent messages** — the sender can edit their own messages; peers (including offline peers,
   through the outbox) receive the edit and the message shows an "edited" label.
2. **Screen share** — share a screen or a window with one peer.
3. **Audio call** — 1:1 voice call over the LAN.
4. **Video call** — 1:1 video call (camera), later small group calls.
5. **Whiteboard** — a shared real-time drawing board inside a conversation.

## Notes for whoever builds these

- Use the existing SignalR hub **only for signalling** (offer/answer/ICE, call invite/accept/reject/end)
  and WebRTC (for example SIPSorcery) for media peer-to-peer on the LAN. Whiteboard strokes can go
  over SignalR directly.
- Each one needs per-OS permissions: camera, microphone, and Screen Recording on macOS.
- All of them must respect the LAN key, and traffic must stay on the local network.
- Keep the hub protocol versioned and the message/conversation model open for new item types (edits,
  call log, board) so the timeline can render them without a schema rewrite.
- Message editing only needs an `EditedUtc` column: `ChatMessage` already carries a `State`.
