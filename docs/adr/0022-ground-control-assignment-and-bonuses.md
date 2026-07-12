# Ground control: opt-in, multi-assignee, optional — bonuses only, never authority

Resolves the open COMMS-6 decision (assignment mechanism + bonus set). Unblocks M4 Slice 4.3.

## Context

COMMS-5 gives *ground control* a read-only mode (map, telemetry, planning, relay view) with no physics authority. COMMS-6 says an *assigned* player earns program bonuses, but left "how you get assigned" and "what the bonuses are" as TBD. It must not become a back-door to physics authority (Art. 1, Art. 6) and must degrade cleanly when nobody staffs it.

## Decisions

### 1. Assignment is opt-in claim/release, multi-assignee, optional

A player *claims* a ground-control assignment the way they *occupy* a station — except it is off-vessel, so it grants no physics authority. **Multiple** players may be assigned at once, and **nobody is required**: an unstaffed program runs at baseline with no penalty. Release is explicit; disconnect auto-releases (mirrors CREW-5 — no reserved post). Assignment is authoritative server state, replicated so everyone sees who is assigned.

### 2. Bonuses apply program-wide while ≥1 player is assigned

Bonuses are a property of the shared program (Art. 8), not of a specific vessel or assignee, and are binary on the *presence* of any assignee (not stacked per head — a second assignee adds coverage/eyes, not multiplied bonuses). While at least one player is assigned, the program gets:

- **(a) Higher telemetry/map refresh** — the ground-control read-model and map update at a faster cadence.
- **(b) Reduced maneuver-node / scan computation noise** — planning and orbital scans are tighter (coheres with the artifact-scan lore where the occupant's science stat cuts localisation noise).
- **(c) Extended effective antenna range/margin** — program vessels get a link-margin bonus ("the ground listens harder").
- **(d) A small science multiplier** — a modest reward for staffing the post.

On the last assignee releasing/disconnecting, everything reverts to baseline.

### 3. Assignment never grants physics authority

Ground control has no station occupancy and no entry in the input→station routing map, so it cannot acquire a physics-authoritative channel (enforced in M4-T10). Bonuses only tune *networked-capability quality* and the read-model — never command authority. A physics/vessel-state command tagged with a ground-control origin is rejected server-side.

```
interface GroundControlAssignment {                 // authoritative, replicated
    bool Claim(PlayerId p);      Release(PlayerId p);
    bool IsAssigned(PlayerId p); int  AssigneeCount { get; }   // >0 => bonuses active
}
// GroundControlBonusModifier applies (a)-(d) at program scope while AssigneeCount > 0.
```

## Alternatives rejected

- **Single slot (one ground controller).** Simpler, but forces a "who staffs it" negotiation and blocks two players from watching different theatres. Rejected — co-op wants many eyes.
- **Auto-assign the first idle player.** No player intent, surprising, and muddies "assignment is a choice." Rejected.
- **Per-assignee stacked bonuses.** Encourages parking alts on the post; rejected in favour of presence-based bonuses.

## Satisfies

COMMS-6 (assignment mechanism + concrete, testable bonus set), reinforces COMMS-5 (read-only, no authority). Bonus (c) rides the M4-T02/T03 link margin; (a)/(b)/(d) tune read-model/assist/science at program scope (Art. 8).
