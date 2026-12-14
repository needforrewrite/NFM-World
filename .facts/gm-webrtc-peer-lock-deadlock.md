# GM froze: WebRTC peer lock vs session.ChatLock

Symptom: a running race froze for everyone, nobody was disconnected, and the game master logged nothing but
`[Worker] The game master stopped sending commands; exiting` ~10 s later. ENet connects/disconnects stopped being
logged too (a spectator registered over HTTP but never connected), because the ENet receive thread was stuck as well.

Cause (race 14: 8-player deathmatch with one browser racer on WebRTC): an ABBA deadlock.

- libdatachannel callback thread: `WebRtcPeer.OnMessage` held the peer's `_gate` while delivering the packet, and
  `RaceOrchestrator.HandlePlayerState` then waited for `session.ChatLock`.
- ENet receive thread: `HandlePlayerState` for a newly wasted car held `ChatLock` and sent the wasted chat line to
  every client; `WebRtcPeer.Send` waited for the peer's `_gate`.
- The tick thread then blocked on `ChatLock` (`CaptureLiveState`), so no worker commands, no flush, no health check.

Rules now in `WebRtcServerTransport`:

- Packets are never delivered while holding the peer's `_gate` (including the post-connect drain; `_draining`
  keeps arrival order).
- `Send` never tears a peer down inline (`TeardownLater`): native deletes block until in-flight callbacks return, and
  the sender may hold a lock that callback is waiting on.

`RaceOrchestrator` logs `Server tick has not completed for N s` once the tick stalls for 5 s.
