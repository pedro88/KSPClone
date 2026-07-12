# Warp-hold: auto-rail a controlled *warp-stable* vessel for the duration of a warp

Lets a crew warp while flying. Previously an *on-rails warp* required **every** vessel to already be on-rails (`WarpPolicy.AllWarpSafe`), so a controlled (active-physics) vessel — the normal case — silently blocked the warp and `RequestWarp` returned `false` with no feedback. The clock stayed at 1×, and bodies with week-to-month periods looked frozen on the map. This is the "planets don't move when I warp" report.

## Context

The current warp model (TIME-3/4/7, ADR-0010):
- A warp is voted, then the FSM sets `MasterClock.Rate` (`WarpStateMachine`, the sole writer of `Rate`).
- **On-rails warp** (>4×) requires `onRailsWarpSafe()` = *all vessels on-rails* — because an active-physics vessel is stepped by PhysX and cannot be fast-forwarded.
- **Demotion** to on-rails (PHYS-3) happens only for an **unattended** + warp-safe vessel. A crewed vessel is never demoted, by design (a human is flying it).

The consequence: you can only high-warp when nobody is aboard anything. But trip planning *is* warping — to a transfer window, to a maneuver node. KSP solves this by putting the active vessel **on-rails** when you engage time-warp (and refuses the warp when the vessel is not in a stable state — under thrust, low in atmosphere, etc.).

The tension is with the constitution:
- **Art. 3** on-rails is the default; physics is the exception. *Supports* railing a coasting vessel.
- **Art. 4** the universe lives but *nothing is faked* — a craft that loses presence is *suspended* at a snapshot, never retro-simulated or rail-snapped. We must not rail-snap a vessel whose state isn't faithfully a conic.
- **Art. 5** local crew always holds local authority. Warp is consensual (TIME-3) and the crew *chooses* to warp, so this isn't authority removal — but the vessel must return to hand-flyable active-physics exactly as it was when the warp ends.

## Decisions

### 1. On an on-rails warp, auto-rail every *warp-stable* vessel — even if occupied

When an on-rails warp goes active, each active-physics vessel that is **warp-stable** is temporarily placed on-rails for the warp and **restored to active-physics when the warp ends** (halt or auto-limit). Occupancy no longer blocks this (it still blocks the *unattended* demotion path of PHYS-3, which is unchanged). A warp requested while any vessel is **not** warp-stable is refused — with a reported reason (no more silent `false`).

*warp-stable* = **not thrusting**, **not in atmosphere**, and **either**:
- **coasting in a stable orbit** — the fitted conic is elliptic with periapsis above the body's surface/atmosphere (a faithful closed-form path, Art. 4 satisfied); **or**
- **at rest on a surface** — landed, near-zero surface-relative velocity.

### 2. Two on-rails representations, because a landed vessel is not a Keplerian orbit

A landed vessel has ~zero velocity, so fitting a Kepler orbit yields a sub-surface ellipse that would **sink the vessel through the ground** under `KeplerPropagator`. So warp-hold distinguishes:

- **Orbital-rail** — a genuinely orbiting vessel: fit the conic from `(r, v)` (the existing `DemotionController` path) and propagate normally.
- **Landed-hold** — a surface-resting vessel: hold its **parent-relative position fixed** for the warp (our bodies do not rotate *positionally* — a landed craft's body-frame offset is constant, so a fixed offset is the physically faithful "on-rails" state; not a fake). Implemented as a held state that resolves world position as `parentWorldPos(t) + fixedOffset`, restored to active-physics at the identical pose on warp end.

Both are **reversible and faithful**: nothing is retro-simulated; the vessel resumes exactly where the closed-form/held state leaves it. This respects Art. 4 — it is the *stable-coast / at-rest* case the article's "suspended, never retro-simulated" clause is protecting, done forward in closed form rather than snapshotted-and-paused.

### 3. Restore is exact and automatic

When the warp ends, every warp-held vessel is promoted back to active-physics at the on-rails/held state's current `(position, velocity, orientation)`. A crew that engaged warp mid-coast finds the vessel hand-flyable again at the warp endpoint (Art. 5). Restore is driven by the same `WarpEnded`/`WarpCommitted` signals the FSM already emits.

### 4. Feedback on refusal (no silent no-op)

`RequestWarp` returning `false` must surface *why* (a vessel is thrusting / in atmosphere / on an unstable trajectory), so the UI can tell the player instead of appearing broken. The game-time and warp rate/state are shown on the map and cockpit so the player always sees whether time is advancing.

```
// warp-stability extends warp-safety with the "stable orbit OR landed" test.
enum WarpStability { Stable, Thrusting, InAtmosphere, Unstable }   // reason on refusal
WarpStability Classify(Vessel v, BodyRegistry bodies);             // Stable => auto-railable
```

## Alternatives rejected

- **Only warp when unoccupied (status quo).** Makes trip planning nearly impossible (you plan *from* a crewed vessel) and gives no feedback. Rejected — it's the reported bug.
- **Physics-warp only while controlled (≤4×).** No policy change, but 4× is useless against multi-week orbital periods; you could never reach a transfer window in reason. Kept as the fallback for *non*-warp-stable vessels, not the answer.
- **Rail a landed vessel as a Kepler orbit.** Simplest code, but sinks the vessel through the surface (sub-surface periapsis). Rejected — violates Art. 4 ("nothing is faked") and is visibly wrong.
- **Suspend (snapshot-and-pause) the controlled vessel during warp.** Reuses the suspension path, but a *suspended* vessel is frozen at a snapshot and does not advance — wrong for a coasting craft that should follow its conic during the warp. Suspension is for vessels that lose all presence, not for warp-hold.

## Satisfies

New **TIME-8** (warp-hold of a controlled warp-stable vessel). Refines the interaction with PHYS-3 (unattended demotion unchanged) and PHYS-7 (surface ground-contact — landed-hold restores to it). Preserves TIME-3/4/7 (vote, auto-limit, warp kinds) and Constitution Art. 3/4/5.
