# KSP Trip Planning — Mechanics Reference (how a player plans & flies a voyage)

How Kerbal Space Program lets a player **plan a journey and execute it** — every UI affordance and the math behind it — analysed so we can build the equivalent for the **Navigator** station, the **map view**, and the **cockpit burn guidance** (NAV-1…7). Written in *our* terms (see `CONTEXT.md`) and cross-referenced to what we already have vs. what is still a gap.

Companion to [orbital-mechanics.md](orbital-mechanics.md) (the Kepler/patched-conics math) — this doc is the **UX + planning-workflow** layer that sits on top of it. Prior-art on *why co-op changes the picture* is in [ksp-multiplayer-prior-art.md](ksp-multiplayer-prior-art.md).

> **Sources:** KSP wiki (maneuver node / navball / transfer pages), the standard astrodynamics results (Hohmann, Vallado/Curtis), and the community planners (Kerbal Engineer Redux, MechJeb, Alex Moon's Launch Window Planner, Astrogator). Formulas are given in our notation; verify edge cases against [orbital-mechanics.md](orbital-mechanics.md).

---

## 0. The planning loop (the whole mental model)

KSP trip planning is one repeating loop. Every widget below serves one of these four steps:

```
   PLAN ─────────► WARP ─────────► EXECUTE ─────────► CORRECT
 (maneuver node)  (to the node)  (burn on the       (residual Δv,
  on the map      auto-limited    navball marker)     next node)
                  to the burn
        ▲                                                  │
        └──────────────────────────────────────────────────┘
```

1. **Plan** — build one or more *maneuver nodes* on the map: a future time + an impulsive Δv. The map shows the resulting *planned trajectory* (patched conics), including any encounter/escape.
2. **Warp** — time-accelerate to the burn. Warp **auto-limits** so you never blow past the node.
3. **Execute** — align the vessel's nose to the node's *burn vector* on the navball and burn, starting *half the burn time before* the node, watching Δv-remaining fall to zero.
4. **Correct** — real (finite, imperfectly-aimed) burns never match the impulsive plan exactly; a small mid-course node cleans it up.

**Where we are:** we have Plan (NAV-1/2, `ManeuverNode`, `MapViewRenderer`, `ClientNavModel`), Warp auto-limit (NAV-5, TIME-4), and Execute guidance (NAV-6/7, `CockpitHud.DrawBurnGuidance`). Correct is just "plan again". The co-op twist: **Plan is the Navigator's job, Execute is the Pilot's** — the two roles that KSP fuses into one player, we split by station (CREW-1).

---

## 1. The navball — the execution instrument

The navball is the attitude+velocity ball at the bottom of the flight view. It answers "where am I pointed, and where am I going?" Trip planning lives on the **map**, but every plan is *flown* against the navball. It has three **speed-display modes** (click the speed readout to cycle):

| Mode | Velocity reference | When you use it |
|---|---|---|
| **Orbit** | relative to the SOI body's centre (inertial) | orbital maneuvers, transfers, nodes |
| **Surface** | relative to the rotating surface | launch, landing, atmospheric flight |
| **Target** | relative to a selected target | rendezvous & docking |

### The markers (each is a direction on the ball)

| Marker | Symbol | Direction | Burn effect |
|---|---|---|---|
| **Prograde** | ⊙ (filled) | along velocity | raises the *opposite* side of the orbit (raise Ap by burning at Pe) |
| **Retrograde** | ⊙ (crossed) | against velocity | lowers the opposite side |
| **Normal / Anti-normal** | ⬢ purple ↑/↓ | ± orbit-plane normal | changes **inclination** (do it at a node — AN/DN) |
| **Radial-in / Radial-out** | ⬣ cyan | toward / away from body | rotates the orbit (shifts periapsis argument) — weak, mostly for node fine-tuning |
| **Target / Anti-target** | ⊗ pink | toward / away from target | rendezvous closing |
| **Maneuver** | 🔵 blue ⊙ | the node's Δv vector | **the burn director** — point the nose here and burn |

The **prograde/normal/radial triad is the orbital frame** — exactly the basis a *maneuver node* stores its Δv in (`ManeuverNode.ProgradeMps/NormalMps/RadialOutMps`). The blue **maneuver marker** is the vector sum of those three rotated into world space at node time. *This is precisely what our `CockpitHud.DrawBurnGuidance` reticle reproduces* (§7).

> **Key intuition players internalise:** to change one side of your orbit, burn at the *other* side. Prograde at periapsis raises apoapsis; retrograde at apoapsis lowers periapsis. Inclination is cheapest to change where you move slowest (apoapsis) and only at the equator-crossing nodes.

---

## 2. Maneuver nodes — the plan object

A maneuver node is the atomic unit of a plan. KSP flow:

1. **Create:** click a point on your orbit in map view → a node appears with a cluster of drag handles.
2. **Shape the Δv** with six handles arranged as three opposed pairs on the orbital triad:
   - **prograde / retrograde** (yellow)
   - **normal / anti-normal** (purple)
   - **radial-in / radial-out** (cyan)
   Dragging a handle adds Δv along that axis; the node's **total Δv** and the **projected post-burn orbit** update live.
3. **Slide in time:** drag the node *along the orbit* to change *when* it fires (it snaps to the orbit path; the node time is what our `ManeuverNode.GameTime` holds). Some builds also let you bump it forward whole orbits ("+1 orbit").
4. **Read the outcome:** the dashed **projected trajectory** shows the resulting conic — new Ap/Pe, or an *encounter* with another body, or an *escape*.
5. **Chain nodes:** you can place a *second* node on the projected orbit (e.g. ejection burn, then a mid-course plane change, then capture). KSP draws each patch off the previous plan. The navball only ever guides you to the **next** node.
6. **Edit precisely:** right-click a node for finer handles; mods (Precise Maneuver, MechJeb) give numeric entry and "add Δv in m/s" buttons.
7. **Delete:** drop the node to discard the plan (no fuel spent — it was only a plan).

### Impulsive assumption (and why it leaks)
A node models the burn as **instantaneous** (all Δv applied at a single instant at `GameTime`). Real burns take time, so KSP's convention is to **centre the burn on the node** — ignite at `node − burnTime/2` (§7). The longer the burn relative to the orbit, the more the impulsive plan diverges from reality → **mid-course correction** needed. This is inherent, not a bug.

**Our mapping:**
- Node data + `Apply` (impulsive Δv → post-burn orbit) → `SimCore.ManeuverNode` ✅ (NAV-1).
- Authoritative, Navigator-owned, replicated → NAV-2/4 ✅.
- Node time is a POI, warp stops at it → NAV-5 ✅.
- **Gaps vs. KSP:** we support **one node per vessel**, not a chain; time-slide and handle-dragging exist as `ClientNavModel` nudges but not KSP's on-orbit drag UX; no "+1 orbit" helper.

---

## 3. Δv — the currency of all planning

Every plan is priced in **Δv (m/s)**. A trip is feasible iff `Σ Δv(legs) ≤ Δv(vessel)`. This is the single number that makes trip planning a *budgeting* game.

### Vessel Δv — the rocket equation (Tsiolkovsky)
```
Δv = v_e · ln(m_wet / m_dry) ,   v_e = Isp · g₀ ,   g₀ = 9.80665 m/s²
```
Per stage; total = sum over stages. `Isp` is the engine's specific impulse (atmosphere-dependent in KSP; vacuum value for space legs). This is exactly the Δv our `CockpitHud.DrawPropulsion` shows, and the basis of burn-time (§7).

### Trip Δv — the Δv map
KSP players lean on a **Δv map**: a chart of the Δv to get from any body/orbit to any other (LKO→Mun transfer, Mun capture, etc.). It's the pre-computed sum of the leg costs in §9–§11. Planning a trip = reading the map, summing the legs, checking against the ship. **For us this is the Navigator's headline readout** and a natural *ground-control* aid (COMMS-5/6).

### TWR — can you even push?
```
TWR = F_thrust / (m · g_local)
```
Δv says *whether* you can do it; **TWR says whether you can do it in time**. Low TWR (< ~0.5) means long burns that smear the impulsive node badly and, near a planet, gravity losses. KSP shows TWR per stage in the VAB and in KER/MechJeb. Relevant to us for **burn-time realism** and launch feasibility.

---

## 4. Patched conics & spheres of influence — how the future is drawn

KSP is a **patched-conics** sim (one gravity source at a time — the current SOI), same model as us (ORBIT-1, ADR-0004). Trip planning is therefore *reading and stitching conic arcs*:

- Your trajectory is a chain of **conic patches**, each valid inside one body's **SOI**, joined at SOI **transitions** (enter a child's SOI → new patch centred on the child; leave → new patch centred on the parent's parent). This is our `TrajectoryPredictor` / `ConicSegment` walk (NAV-3).
- **Encounter marker:** when a plan's path crosses a body's SOI, the map draws an *entry* marker and the projected capture/flyby conic *inside* that body's SOI. This is the "did I hit the Mun?" feedback loop — you tweak the node until the encounter appears and its periapsis is where you want.
- **Escape marker:** a path leaving the current SOI shows the exit and continues on the parent conic.
- **Conic patch draw modes:** KSP has a setting (0–3) for *how* future patches are drawn — relative to the moving body vs. a fixed frame. Mode 3 (relative to the body at the *time you arrive*) is the intuitive one for encounters. Purely a rendering choice; the physics is identical. **We'll want an equivalent map-render option.**

> **Known limitation we share with reality:** our `StateVectorToOrbit` is elliptic-only, so `TrajectoryPredictor` stops at a transition whose new-frame conic is hyperbolic. KSP draws hyperbolic flyby arcs; **that's our documented follow-up** (see `tasks/M6.md`).

---

## 5. The map view — the planning surface

Everything you *read* while planning:

| Element | What it tells you |
|---|---|
| **Your orbit** (solid) | current path; hover for Ap/Pe altitudes + times |
| **Apoapsis / Periapsis** markers (Ap/Pe) | highest/lowest points + ETA to each |
| **Ascending / Descending node** (AN/DN) | where your orbit crosses a *reference plane* (the target's or the equator) + the **relative inclination** — the two spots to do a plane change |
| **Projected trajectory** (dashed) | the post-node conic(s) (§2/§4) |
| **Node markers** | each maneuver node + its Δv + estimated burn time |
| **Encounter / escape markers** | SOI crossings on the plan (§4) |
| **Closest-approach markers** (target mode) | the two points of nearest approach to the target + separation distance & relative speed (§8) |
| **Orbit info** | Ap, Pe, inclination, period, time-to-Ap/Pe, SMA, eccentricity |

**Our mapping:** `MapViewRenderer` draws bodies' orbits, the vessel orbit, the node and its planned trajectory (NAV-4) ✅. **Gaps:** AN/DN + relative-inclination markers, closest-approach markers, and a live orbit-info panel are not yet drawn — all are pure reads off the conics we already compute.

---

## 6. Time warp interaction (getting to the burn)

- **On-rails warp** compresses coasting time. Planning is useless if you skip the burn, so KSP offers **"warp to next maneuver"** (stops ~1 min before the node) and generally won't let high warp run *through* a node.
- This is our **POI auto-limit** (TIME-4 / NAV-5): the node time is a POI and `WarpAutoLimit`/`MasterClock.ClampTo` halts the clock exactly there. ✅
- **Co-op note:** warp is shared program-wide (one master clock, Art. 1/2). Unlike solo KSP, one crew member warping to a Navigator's node affects everyone on the clock — a real design consideration for M-later.

---

## 7. Executing a burn — from plan to throttle

This is the moment the plan meets the ship, and where **cockpit burn guidance** (NAV-6/7) lives. KSP's execution instruments:

1. **Maneuver marker on the navball** (blue ⊙): the world-space direction of the node's Δv. **Point the nose at it and hold** (SAS "maneuver hold" mode auto-aligns; manual pilots fly to it). → our reticle + `align°` in `DrawBurnGuidance` ✅.
2. **Estimated burn time**: from the rocket equation, how long at full throttle to deliver the node's Δv:
   ```
   t_burn = (m₀·v_e / F) · (1 − e^(−Δv / v_e))
   ```
   (constant thrust; `v_e = Isp·g₀`). → our `duration` readout ✅.
3. **Start-burn lead**: because the burn is finite, ignite at **`T− t_burn/2`** so the burn is *centred* on the node. KSP shows a "start burn in …" countdown that flips to a live burn timer. → our centred `ignite in / BURN NOW` logic ✅.
4. **Δv-remaining indicator**: a bar/number that starts at the node's Δv and **falls to zero** as you burn; you cut the throttle at zero. → our `Δv rem` via `v_e·ln(m₀/m)` ✅.
5. **Throttle discipline**: throttle down in the last few % to hit zero precisely and avoid overshoot; very long burns get split across multiple periapsis passes (Oberth-friendly) and re-planned.

> **KSP's node-tracking subtlety:** as you burn, the *remaining* node shrinks and its marker direction can drift (the burn changes your state, so the ideal remaining-Δv direction changes). KSP recomputes the marker continuously. Our reticle recomputes the burn frame every frame off the live orbit, which reproduces this. A pure "aim once and hold" only works for small burns.

**Design boundary for us (Constitution Art. 5):** KSP's SAS *auto-executes* the node. We deliberately **do not** — the Pilot hand-flies to the reticle; guidance is presentation, never authority. An "auto-point-to-node" SAS mode is a separate, opt-in capability (noted in `CONTEXT.md` maneuver-node entry: "auto-execution is a later addition").

---

## 8. Rendezvous (meeting another vessel)

The hardest routine trip. In **target mode** the navball & map switch to target-relative:

1. **Match planes** first: burn normal/anti-normal at AN/DN to drive **relative inclination → 0** (§10). Cheaper before you're close.
2. **Set up an intercept**: a Hohmann-like transfer (§9) but timed so you arrive where the *target* will be — KSP shows **closest-approach markers** with separation distance; tweak a prograde/retrograde node until the two markers nearly coincide (separation → a few km).
3. **Close**: at closest approach, switch navball to target mode and **burn retrograde relative to target** (anti-target-velocity) to kill relative speed; nudge toward the target and repeat until relative velocity ≈ 0 within docking range.

**Closest approach** is found numerically (sample relative separation `|r_a(t) − r_b(t)|` over the coast and minimise). **Relative velocity** at that point sizes the matching burn.

**Our mapping:** none of this exists yet — no target-relative navball, no closest-approach solver, no target mode. It's a clear **future NAV slice** and a strong co-op moment (Navigator sets up the intercept, Pilot closes). Docking itself is `DockingSystem` (already in SimCore, bubble side).

---

## 9. Interplanetary transfers — the flagship plan

Going from a parking orbit around body A to an orbit around body B (both orbiting the same parent, e.g. two planets around the star). Four sub-problems:

### 9a. The heliocentric Hohmann transfer (the reference cost)
Circular orbits radius `r₁ → r₂` around parent `μ`:
```
a_t   = (r₁ + r₂) / 2                      # transfer ellipse SMA
v₁    = √(μ/r₁)          v₂ = √(μ/r₂)      # circular speeds
v_p   = √(μ(2/r₁ − 1/a_t))                 # transfer speed at r₁
v_a   = √(μ(2/r₂ − 1/a_t))                 # transfer speed at r₂
Δv₁   = |v_p − v₁|                          # departure (ejection) burn
Δv₂   = |v₂ − v_a|                          # arrival (capture) burn
t_tr  = π·√(a_t³/μ)                         # half the transfer-ellipse period
```
This is exactly `TransferPlanner.Plan` (departure/arrival Δv + transfer time). ✅

### 9b. The transfer window (phase angle)
You may only depart when B is **ahead of A by the right phase angle**, so B arrives at the transfer apoapsis when you do:
```
φ_required = π − n_B · t_tr ,   n_B = √(μ/r₂³)         # (radians; B ahead of A)
```
Equivalently `φ = 180° − (t_tr / T_B)·360°`. When the *current* phase angle matches `φ_required`, it's launch time. This is our `TransferPlan.PhaseAngle` (`WrapPi(π − n_T·t_tr)`) ✅.

**Synodic period** — how long between windows:
```
T_syn = 1 / |1/T_A − 1/T_B| = T_A·T_B / |T_A − T_B|
```
Miss a window → wait `T_syn`. This is why *timing* is half of trip planning. (Community tools: Alex Moon's Launch Window Planner and pork-chop plots visualise the full Δv-vs-departure-date landscape; we surface the *next* window only, for now.)

### 9c. The ejection burn (from a parking orbit, out of A's SOI)
The Hohmann `Δv₁` is a **heliocentric** velocity change. From a *parking orbit* you don't have it for free — you leave A's SOI on a **hyperbola** whose excess speed `v_∞` equals that required change:
```
v_∞  = Δv₁ (the heliocentric departure delta)          # hyperbolic excess speed
v_ej = √(v_∞² + 2μ_A/r_park)                            # speed needed at parking radius
Δv_ejection = v_ej − √(μ_A/r_park)                      # the actual burn you make
e_hyp = 1 + r_park·v_∞²/μ_A                             # ejection hyperbola eccentricity
ν_∞  = arccos(−1/e_hyp)                                 # asymptote true anomaly
```
The **ejection angle** (where in the parking orbit to burn, measured from A's prograde/retrograde direction) is derived from `ν_∞` so the hyperbola's outgoing asymptote points the right way relative to A's motion. KSP players eyeball this with the node's encounter feedback; tools compute it. **Note the Oberth benefit baked in:** `√(v_∞² + 2μ/r)` at low `r_park` costs *far less* than `v_∞` applied at SOI edge — burn deep in the gravity well.

**Our gap:** `TransferPlanner` returns the heliocentric `Δv₁` as an approximate ejection burn (documented as "an approximate ejection burn" in `ClientBootstrap.DrawTransferPanel`). The *proper* ejection-burn Δv, angle, and node placement are not yet computed — a well-scoped NAV enhancement.

### 9d. Mid-course & arrival
- **Mid-course correction:** a small node partway to fine-tune the encounter periapsis (cheap far from bodies).
- **Capture:** burn retrograde at arrival periapsis (`Δv₂`, or more for a low orbit) to drop into orbit around B.
- **Aerobraking:** if B has an atmosphere, dip into it to shed speed *for free* instead of a capture burn — plan the periapsis to a target altitude (too low = destruction, too high = no capture). KSP mods (Trajectories) predict the aerobrake result.

---

## 10. Inclination / plane changes

To change orbital plane, burn **normal/anti-normal at the ascending or descending node** (where the current and target planes cross):
```
Δv_plane = 2 · v · sin(Δi / 2)               # v = orbital speed at the node
```
Cost scales with **speed at the node** → do it at **apoapsis** (slowest) when possible, or fold it into the transfer/ejection burn (a combined vector is cheaper than two separate burns). Large plane changes are brutally expensive — this is why matching planes *early and cheaply* (§8) matters. KSP surfaces the AN/DN markers + relative inclination on the map; we don't draw them yet (§5 gap).

---

## 11. Gravity assists (flybys)

Use a body's motion to change your heliocentric velocity **for free** (no fuel): fly through its SOI and let the flyby rotate your velocity vector. Planning is mostly manual in stock KSP — place a node to set up the first encounter, then read the *post-flyby* conic and iterate. Multi-flyby trajectories (e.g. Eve→Kerbin→Jool) are a mod/tool domain. **Out of scope for early milestones**, but the patched-conics predictor already produces the post-flyby conic once hyperbolic patches are supported (§4 limitation).

---

## 12. Landing & descent (brief)

Not "travel between bodies", but part of a full trip:
- **De-orbit:** retrograde burn to drop periapsis into the surface/atmosphere.
- **Suicide (hover-slam) burn:** for airless bodies, the fuel-optimal descent — burn retrograde as late as possible so you reach zero velocity at zero altitude. Requires a landing-point/altitude predictor (`√` of a lot of TWR-dependent math; mods do it). 
- **Landing prediction:** with atmosphere, Trajectories-style predictors show the impact point accounting for drag.

Relevant later; ties to the physics bubble (M1) and surface contact, not the on-rails planner.

---

## 13. Community tools — what info they surface (informs our Navigator / ground-control UX)

KSP's stock tools are minimal; the ecosystem fills the gap. What they display is a **feature backlog** for our Navigator + ground-control (COMMS-5/6):

| Tool | Surfaces |
|---|---|
| **Kerbal Engineer Redux (KER)** | live Δv per stage, TWR, burn time, orbital readouts, suicide-burn altitude |
| **MechJeb** | all of KER **+ autopilot execution** (node exec, ascent, rendezvous, landing) — the auto-execution we intentionally gate behind Art. 5 |
| **Alex Moon's Launch Window Planner / Transfer Window Planner** | pork-chop plots: Δv & travel time across a grid of departure/arrival dates — the *best* window, not just the next |
| **Astrogator** | one-click transfer nodes to any body, with ejection angle solved |
| **Trajectories** | atmospheric descent / aerobrake impact prediction |

**Takeaway for us:** our headline Navigator readouts should be KER-grade (Δv, TWR, burn time, orbital elements, transfer Δv+window), and *ground control* is the natural home for the heavier planners (pork-chop, multi-leg) — planning aid, never authority (ADR-0022, COMMS-6b "reduced maneuver-node computation noise").

---

## 14. Precision, determinism & the co-op split

- **Impulsive vs. finite:** nodes are impulsive; real burns are finite and centred on the node (§7). Divergence grows with burn time / low TWR → mid-course corrections are *expected*, not failures.
- **Marker drift during burn:** the remaining-Δv direction changes as you burn; recompute the burn frame continuously (we do, per frame).
- **Determinism (our constraint, ADR-0009):** the *plan* (Kepler/conic math) is engine-agnostic, deterministic C# in SimCore — identical on server and every client (NAV-4 relies on this). The *execution* runs through PhysX in the bubble and is **not** bit-deterministic; that's fine because the server is authoritative and clients reconcile (we never try to match burns bit-for-bit).
- **The co-op reframing:** KSP is one player doing plan+warp+execute serially. We split it across stations on one shared clock:
  - **Navigator** owns the plan (nodes, map, transfers) — NAV-1/2, CREW-1.
  - **Pilot** owns execution (attitude, throttle to the reticle) — Art. 5.
  - **Ground control** owns the heavy planning aids and gets program-wide bonuses — COMMS-5/6.
  - **Everyone** shares the master clock, so "warp to the node" is a *group* action (Art. 1/2) — a genuinely new design space KSP never had.

---

## 15. Mapping summary — KSP mechanic → our status

| KSP mechanic | Our system | Status |
|---|---|---|
| Maneuver node (impulsive Δv in prograde/normal/radial) | `SimCore.ManeuverNode` + `Apply` | ✅ NAV-1 |
| Node authoritative & replicated | server-owned, wire codec | ✅ NAV-2/4 |
| Projected (patched-conics) trajectory | `TrajectoryPredictor` / `ConicSegment` | ✅ NAV-3 (elliptic-only; hyperbolic TODO) |
| Warp stops at the node | POI auto-limit | ✅ NAV-5/TIME-4 |
| Map: bodies, orbit, node, planned path | `MapViewRenderer` | ✅ NAV-4 |
| Navball maneuver marker (burn director) | `CockpitHud.DrawBurnGuidance` reticle + `align°` | ✅ NAV-6 |
| Estimated burn time + centred start | rocket-equation `t_burn`, ignite at `−t_burn/2` | ✅ NAV-7 |
| Δv-remaining indicator | `v_e·ln(m₀/m)` | ✅ NAV-7 |
| Hohmann transfer Δv + time + phase angle | `TransferPlanner.Plan` | ✅ (heliocentric) |
| **Proper ejection burn** (Δv, angle, node) | `EjectionPlanner` (Oberth vis-viva Δv + ejection angle) | ⚠️ Δv+angle done (NAV-9); precise node *timing* (asymptote alignment) still approximate (§9c) |
| **AN/DN + relative-inclination markers** | — | ❌ gap (§5/§10) |
| **Node chaining** (multi-burn plans) | `Vessel.ManeuverNodes` ordered plan, replicated, chained trajectory | ✅ (NC-1..3); inter-node SOI transitions still unmodelled |
| **Target mode + closest approach + rendezvous** | — | ❌ gap (§8) |
| **Pork-chop / best-window planner** | next window only | ❌ gap (§9b) — ground-control candidate |
| **Aerobrake / descent prediction** | — | ❌ later (§9d/§12) |
| **Auto-execute (SAS maneuver hold)** | intentionally excluded | 🚫 by design (Art. 5) |
| **Gravity-assist planning** | predictor-ready | ⏸ blocked on hyperbolic patches (§11) |

**Suggested next NAV slices, in rough priority:** (1) AN/DN + orbit-info map readouts (cheap, high value), (2) proper ejection-burn solver, (3) node chaining, (4) target mode + rendezvous. Each stays spec-first, one thin slice.
