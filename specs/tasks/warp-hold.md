# Warp-hold — code-ready tasks (TIME-8, ADR-0023)

> Fixes the "planets don't move when I warp" report: an on-rails warp was silently refused while any vessel was under active physics (`WarpPolicy.AllWarpSafe` requires *all* on-rails), so the clock stayed at 1× and week-to-month-period bodies looked frozen. Let a crew warp while flying by *warp-holding* every **warp-stable** vessel on-rails for the warp and restoring it at the end. Terms in *italics* are in CONTEXT.md. Spine order: readout/feedback (visible immediately) → orbital auto-rail → landed-hold.

## Slice W1 — Time & warp readout + refusal feedback + usable multipliers

### WH-T01 — Map/cockpit game-time + warp-rate readout, refusal feedback, warp multiplier ladder
- **Satisfies:** TIME-8 (feedback clause), supports TIME-2/3/7
- **Depends on:** —
- **Blocked by:** —
- **Intent:** Make time *visible* and warp *controllable*. Today the only warp UI is a fixed-x1000 dev stub (F1) and nothing shows the clock or warp state, so a refused warp is indistinguishable from a broken one. Add a game-time + warp-rate/state readout to the map and cockpit, surface the refusal reason, and replace the single fixed multiplier with a ladder that reaches on-rails-useful rates.
- **Touches:** `ClientBootstrap` (map HUD: clock + `x{rate}` + warp state; a warp-rate ladder e.g. 1 / 5 / 50 / 1 000 / 100 000 / 1 000 000; show a refusal toast), `CockpitHud` (small mission-clock + warp indicator), `ClientNetPeer`/`ServerNetHost` (carry a warp **refusal reason** back to the requester — a small result/telemetry field), `WarpStateMachine.RequestWarp` (return/emit a reason enum instead of bare `false`).
- **Steps:**
  1. Client reads `peer.ServerGameTime` (already replicated) — format a mission clock (Yd HH:MM:SS from game-seconds) and draw it on the map and cockpit.
  2. Draw the warp state: `Idle 1×` / `Voting` / `Active x{rate}`; source the rate from replicated warp state (add it to the handshake/telemetry if not already replicated).
  3. Replace the fixed `_onRailsMultiplier` stub with a rate ladder + up/down keys (e.g. `.`/`,` like KSP) on the map; requesting a rate sends `RequestWarp`.
  4. `RequestWarp` returns a reason (`Accepted` / `AlreadyWarping` / `NotConnected` / `KindMismatch` / `NotWarpStable{vesselId, reason}`); the transport relays it; the client shows a short message ("cannot warp: vessel thrusting").
  5. No policy change here — a non-warp-stable vessel still blocks; this slice only makes the block *visible* and the rates *useful*.
- **Acceptance:** In-editor: the mission clock and warp indicator show on map+cockpit; requesting a warp while landed shows a clear refusal reason (until W3 lands); at a high on-rails rate from a stable orbit (after W2) the clock visibly advances and planets move on the map.
- **Est:** M

## Slice W2 — Auto-rail a controlled, orbiting, warp-stable vessel

### WH-T02 — Warp-stability classifier (stable orbit / landed / blocked + reason)
- **Satisfies:** TIME-8
- **Depends on:** —
- **Blocked by:** —
- **Intent:** One authoritative predicate that decides whether a vessel can be warp-held, and *why not* if it can't — replacing `WarpSafeEvaluator`'s occupancy-blind "no thrust, not in atmosphere" for the warp path.
- **Touches:** a `WarpStability` classifier in SimCore (`enum {Stable, Thrusting, InAtmosphere, Unstable}`; `Classify(Vessel, BodyRegistry) → WarpStability` plus an `IsLanded` distinction for W3), reused by `WarpStateMachine`'s on-rails gate, unit tests.
- **Steps:**
  1. `Thrusting` if `vessel.ThrustActive`; `InAtmosphere` if under atmosphere (host-reported flag, false today).
  2. Fit the conic from cached `(r, v)` (as `DemotionController.TryDemote` does). Elliptic with periapsis > surface radius ⇒ `Stable` (orbital). Fit throws / periapsis ≤ surface with non-trivial speed ⇒ `Unstable`.
  3. Near-zero surface-relative speed at ~surface radius ⇒ landed (still `Stable`, but flagged landed for W3's held path).
  4. Pure/deterministic (SimCore, no engine refs). Unit-test each branch with crafted state vectors.
- **Acceptance:** Unit tests: a circular LEO vessel ⇒ `Stable`; a thrusting one ⇒ `Thrusting`; a sub-surface/near-zero-velocity landed one ⇒ `Stable`+landed; a steep suborbital lob ⇒ `Unstable`.
- **Est:** S

### WH-T03 — Warp-hold orbiting vessels on warp activate; restore on warp end
- **Satisfies:** TIME-8
- **Depends on:** WH-T02
- **Blocked by:** WH-T02
- **Intent:** On on-rails warp activation, auto-rail every `Stable` (orbital) active-physics vessel regardless of occupancy, and restore it when the warp ends. Occupancy still blocks the *unattended* PHYS-3 demotion — that path is unchanged.
- **Touches:** `WarpStateMachine` on-rails gate (allow the warp when every vessel is `Stable`, not only already-on-rails; report reason otherwise via WH-T01), `ServerSimulation`/`DemotionController` (a `WarpHoldController` that, on `WarpStarted`, demotes each `Stable`-orbital vessel and records it; on `WarpEnded`/`WarpCommitted`, promotes each held vessel back via `Promotion` at the current on-rails state), tests.
- **Steps:**
  1. Replace the `onRailsWarpSafe` predicate with "every vessel is `Stable` (WH-T02)"; on refusal, carry the first blocking `(vesselId, reason)`.
  2. On `WarpStarted`, for each occupied active-physics `Stable`-orbital vessel: reuse `DemotionController` orbit-fit + `State = OnRails`, remembering it was warp-held (so PHYS-3's unattended logic doesn't double-handle it).
  3. On `WarpEnded`/`WarpCommitted`, promote every warp-held vessel back to active-physics at its current on-rails `(r, v, orientation)` and clear the held set.
  4. Landed vessels are classified `Stable`+landed but deferred to W3 (until then, treat landed as blocking with reason "landed-warp pending" so nothing sinks).
- **Acceptance:** Headless: a crewed vessel in a stable orbit + an on-rails warp request ⇒ warp activates, vessel goes on-rails, clock advances at rate, and on halt the vessel is active-physics again at the warp-endpoint state. A crewed vessel under thrust ⇒ warp refused with `Thrusting`.
- **Est:** M

## Slice W3 — Landed-hold (warp from the surface without sinking)

### WH-T04 — Landed-hold on-rails representation + warp-hold for landed vessels
- **Satisfies:** TIME-8, coheres with PHYS-7
- **Depends on:** WH-T03
- **Blocked by:** WH-T03
- **Intent:** A surface-resting vessel has ~zero velocity, so a fitted Kepler orbit is sub-surface and would sink it under `KeplerPropagator`. Add a *landed-hold* on-rails state that keeps the vessel's **parent-relative position fixed** (faithful because bodies don't rotate positionally), so a landed craft warps in place and restores to its ground pose.
- **Touches:** `Vessel` (a landed-hold marker + stored parent-relative offset, or a dedicated held-state field), `SimWorld.SyncOnRailsVessels` (resolve a landed-held vessel's world position as `parentWorldPos(t) + offset`, bypassing the Kepler propagator), `WarpHoldController` (hold/restore landed vessels), `PoiScanner`/persistence tolerance for the held state, tests.
- **Steps:**
  1. Add a held-state representation carrying the SOI parent + fixed parent-relative offset (and orientation) captured at warp start.
  2. In `SyncOnRailsVessels`, branch: landed-held ⇒ `CachedWorldPosition = WorldPositionOf(parent, t) + offset`, `CachedWorldVelocity = parent's world velocity` (co-moving), skip Kepler.
  3. On warp end, promote back to active-physics at exactly that pose so PHYS-7 ground-contact re-engages with no jump.
  4. Include landed vessels in WH-T02's `Stable` set for the warp gate (remove the W3 "landed blocks" stopgap from WH-T03).
  5. Tests: a landed vessel warp-held for N seconds stays at the same body-relative offset (does not sink) and restores to its ground pose.
- **Acceptance:** In-editor: on the launch pad, engage a high on-rails warp — the clock races, planets visibly move on the map, the craft stays put on the pad, and ending the warp leaves it resting normally (no fall-through, no drift).
- **Est:** M
