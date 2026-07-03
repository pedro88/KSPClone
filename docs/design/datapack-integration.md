# Data pack — integration notes & open arbitrations

Status: proposal · Audience: both maintainers · Rule honoured: **no spec.md edits in this PR** —
every arbitration below goes through the SDD pipeline (spec first) before any code.

## What this PR contains

`content/config/` — five cross-validated catalogs (parts+failures+spares, crew, star system,
tech tree, missions), `tools/validate_datapack.py` (CI-ready, exit code), and a GitHub Actions
job locking their invariants. **No code, no spec edits, no Assets/ changes** — deliberately
mergeable without arbitration.

Each celestial body carries a `sim` block whose fields match `KSPClone.SimCore.Orbit` /
`CelestialBody` exactly (radians, SI, `epochGameTime = 0`), so the future JSON loader for
`BodyRegistry` (M0-T4 follow-up) is a trivial loop. Vocabulary in descriptions follows
CONTEXT.md where applicable; remaining FR prose is content-facing, not spec-facing.

## Open arbitrations (spec first — decide before the follow-up PRs)

**A1 — Warp conditions.** The unanimous vote + POI auto-limit is the contract and is
implemented (`WarpAutoLimit`, `WarpSafeEvaluator`). Proposal: extend `WarpSafeEvaluator`'s
conjunction over milestones (EVA in progress, repair in progress, launch countdown), and
treat a *predicted reliability failure* as a new POI kind so warp halts at the failure
instant for free (closed-form first-failure sampling exists, see FailureRolls note below).

**A2 — Tech-tree schema (M5-T01).** `tech_node.science_cost` alone cannot express the
multi-resource tree. Minimal extension: `resource_costs JSONB NOT NULL DEFAULT '{}'` on
`tech_node` + a `resource_ledger(program_id, resource_id, amount)` table fed by the
recovery rule (resources credit R&D only when recovered on the home world). Backwards
compatible with the written M5 tickets.

**A3 — Station capability split.** `Station{Pilot, Engineer, Navigator}` + ADR-0016 stand.
The data pack's crew/station content assumed staging under Pilot; repo puts it under
Engineer — repo wins, content descriptions to be touched up when M2 lands. Candidate
spec extensions from the design docs: navigator→pilot node handover, master alarm
visible from all stations, solo "merged stations" mode.

**A4 — World scale ADR.** Nothing fixes the system scale. Proposal: ADR-0017
"KSP-scale worlds" (radii ~1/10, real surface gravities, hyper-density accepted,
star irradiance calibrated so the home world sits at 288 K). The shipped system
already satisfies it.

**A5 — Transport-specific examples.** External design snippets assumed Netcode for
GameObjects; the repo is LiteNetLib behind `ITransport`/`WireCodec`. The *patterns*
(capability-gated inputs, dirty-mask part sync, full snapshot on dock-merge) port
as-is; the RPC examples do not. Port target: `Net/` layer, when M2/M3 need them.

**A6 — Stochastic failures vs structural failures.** `StructuralFailureSystem`
(deterministic, load-threshold joints, ADR-0005) and the data pack's reliability/wear
model (stochastic, per-part) are complementary families. Proposal: one spec section
naming both, with the FailureRolls sampler (xoshiro256** per part-stream, geometric
closed form under on-rails warp) as the stochastic arm — server-only, deterministic
per mission seed.

## Suggested follow-up PRs (in risk order)

1. `BodyRegistry` JSON loader ← `star_system_v1.1.json` (M0-T4 gains 14 real bodies).
2. ADR-0017 + spec.md edits for A2 (unblocks M5 content).
3. FailureRolls port to `Vector3d`/SimCore + failure-as-POI (after A1/A6).
4. Crew/station content wiring as M2 lands (after A3).

## Data pack invariants (enforced by CI)

Part/mode/spare cross-references resolve; every part is unlockable exactly once;
the tech tree is a DAG and every resource cost is reachable with strict-ancestor
capabilities (no deadlock); the mission tree is a DAG, covers each artifact exactly
once, honours the Aiguilles→Cœur narrative dependency; lore fragments sum to 12 and
alloy distribution (11) covers the final-tier cost (6); every `sim` block matches its
human-readable orbit to 1e-9 rad.
