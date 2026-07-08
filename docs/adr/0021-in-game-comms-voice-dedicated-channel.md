# In-game comms is voice on a dedicated, CommNet-gated channel

Resolves the open spec item "in-game comms modality" and plan decision **P-2** (comms transport). Unblocks M4 Slice 4.2.

## Context

COMMS-2 says a vessel in *blackout* loses its *networked capabilities*, "including in-game comms." That was untestable until we fixed *what* in-game comms is (text / voice / data / pings) and *how* it travels (reuse the snapshot/replication transport vs a separate channel — P-2). The channel must be a `NetworkedCapability` so the M4-T04 blackout gate cuts it by construction, and it must not touch physics authority (Art. 1).

## Decisions

### 1. The modality is voice

First-cut in-game comms is a **voice channel** between players, gated by the *CommNet* link. Out-of-band voice (Discord, etc.) is explicitly *not* gated — only the in-game channel is, so losing signal in-fiction silences the in-game voice while players can still talk on their own tools.

### 2. Voice rides a dedicated channel, not the replication transport (P-2)

Voice is realtime, loss-tolerant, jitter-sensitive, and bursty in a way that is nothing like the authoritative state snapshots (ordered/sequenced, correctness-critical). Mixing them would couple audio QoS to the sim wire and let voice bandwidth starve state. So in-game voice uses a **separate transport channel**, opened alongside the existing connection but carrying only voice frames.

### 3. The server routes voice over the CommNet; the router treats frames as opaque

The server-authoritative part is *routing + gating*, not audio. `CommsRouter` resolves sender/recipient endpoints to `CommNode`s, reuses the M4-T02 reachability path, and delivers a frame only if a path exists AND both endpoints pass `BlackoutGate` for `InGameComms`. A no-path send is dropped with a "no signal" result — never queued-forever (Art. 4, "nothing is faked"). The voice *payload* is an opaque byte frame to the router, so routing/gating is unit-testable with dummy frames, independent of the codec.

### 4. Audio DSP is client Unity work, isolated behind `ICommsChannel`

Mic capture, encode (Opus-class), jitter buffer, decode, and mixed playback live entirely client-side and are **not** headless-testable. They sit behind a server-facing `ICommsChannel` interface so the routing/gating slice (M4-T07) is built and tested against opaque frames, and the real audio pipeline (M4-T08) attaches later without touching the gate or router.

```
interface ICommsChannel {              // server-facing, transport-agnostic
    void Send(VesselId from, VoiceFrame frame);      // frame = opaque bytes + seq
    event Action<VesselId, VesselId, VoiceFrame> Delivered; // (from, to, frame)
}
```

## What this is not

- **Not** a text/ping system. Shared map markers/pings may come later as a separate `NetworkedCapability`; they are out of this decision.
- **Not** an audio-codec choice. The codec/jitter/mixing design is deferred to the M4-T08 client slice; this ADR only fixes modality, transport shape, and the routing/gating contract.

## Alternatives rejected

- **Text + pings first (voice deferred, out-of-band).** The lighter, more testable option and the original M4-T06 recommendation — rejected in favour of shipping real in-game voice now.
- **Reuse the replication channel.** Simplest plumbing, but couples realtime lossy audio to the correctness-critical ordered state wire; rejected for QoS isolation.

## Satisfies

COMMS-2 (now testable: in-game voice is cut in blackout, out-of-band is not), resolves P-2 (dedicated channel). The channel registers as the `InGameComms` `NetworkedCapability` so the M4-T04 gate cuts it by construction.
