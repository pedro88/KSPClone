#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore
{
    public sealed class Vessel
    {
        public VesselId Id { get; }
        public Orbit Orbit { get; set; }
        public VesselState State { get; set; } = VesselState.OnRails;

        /// <summary>
        /// Bubble that owns this vessel when <see cref="State"/> is
        /// <see cref="VesselState.ActivePhysics"/>. <c>null</c> otherwise.
        /// </summary>
        public BubbleId? BubbleId { get; set; }

        /// <summary>
        /// Vessel-side clock. For on-rails vessels this is pinned to the
        /// master clock (Constitution Art. 4: the universe stays synced
        /// even when empty). For suspended active-physics vessels it
        /// pauses at the snapshot time (M1).
        /// </summary>
        public double VesselClockSeconds { get; set; }

        /// <summary>
        /// Most recently evaluated world-frame state, populated by
        /// <see cref="SimWorld.Tick"/> for on-rails vessels.
        /// </summary>
        public Vector3d? CachedWorldPosition { get; set; }
        public Vector3d? CachedWorldVelocity { get; set; }

        /// <summary>
        /// Landed-hold (TIME-8, ADR-0023): while on-rails for a warp, a
        /// surface-resting vessel is held at this fixed parent-relative position
        /// instead of being propagated as a Kepler orbit (whose near-zero-velocity
        /// fit would be sub-surface and sink it). Non-null only during a warp-hold
        /// of a landed vessel; cleared when it is promoted back to active-physics.
        /// <see cref="SimWorld.Tick"/> resolves its world position as
        /// <c>parentWorldPosition(t) + HeldSurfaceOffset</c>.
        /// </summary>
        public Vector3d? HeldSurfaceOffset { get; set; }

        /// <summary>
        /// Most recently evaluated local-frame state inside the bubble
        /// (only meaningful while <see cref="State"/> is
        /// <see cref="VesselState.ActivePhysics"/>). The host updates these
        /// from the rigidbody each fixed tick so the sim core can observe
        /// the vessel without taking a Unity dependency.
        /// </summary>
        public Vector3d? CachedLocalPosition { get; set; }
        public Vector3d? CachedLocalVelocity { get; set; }

        /// <summary>
        /// Most recent angular velocity (rad/s, world axes) of the active
        /// rigid body, written back by the integrator each tick. Replicated
        /// in the snapshot so the client reconciler resets the full predicted
        /// state (ADR-0013 §8). Null while on-rails.
        /// </summary>
        public Vector3d? CachedAngularVelocity { get; set; }

        /// <summary>
        /// Most recent world-frame orientation of the active rigid body, written
        /// back by the integrator each tick and replicated in the snapshot so the
        /// client can render (and predict) the true attitude instead of guessing
        /// it from the velocity heading (ADR-0019). Null while on-rails.
        /// </summary>
        public Quaterniond? CachedOrientation { get; set; }

        /// <summary>
        /// Highest pilot-input client tick the server has applied to this
        /// vessel (the reconciliation ack — ADR-0013 §7). Stamped into every
        /// snapshot so the client can reset to authoritative state and replay
        /// only its still-unacked inputs. 0 until the first input is applied.
        /// </summary>
        public long LastProcessedClientTick { get; set; }

        /// <summary>
        /// True if at least one of the vessel's engines is producing
        /// thrust this tick. Reported by the integrator; consulted by
        /// <see cref="WarpSafeEvaluator"/> to keep an active burn from
        /// being demoted to on-rails mid-throttle (PHYS-3).
        /// </summary>
        public bool ThrustActive { get; set; }

        /// <summary>
        /// Pilot-throttle command in [0..1]. Written by the input channel
        /// (M1-T08) from the pilot's client; read by the integrator each
        /// tick to drive engine force and propellant consumption.
        /// </summary>
        public double ThrottleCommand { get; set; }

        /// <summary>
        /// Pilot attitude command as a (pitch, yaw, roll) rate triple
        /// in radians per second. Written by the input channel; read by
        /// the integrator and applied as torque on the rigidbody
        /// (M1-T08, Slice 1.2).
        /// </summary>
        public Vector3d AttitudeCommand { get; set; }

        /// <summary>
        /// The vessel's ordered *maneuver-node* plan (NAV-1/2), earliest first —
        /// a chain of burns (ejection → correction → capture). Authoritative
        /// state owned by the Navigator station (CREW-1); written only by
        /// <see cref="ServerSimulation.SubmitManeuverNode"/> via
        /// <see cref="SetManeuverNodes"/>, never by a client. Each node's time is
        /// a POI (NAV-5) and the chain drives the replicated *planned trajectory*
        /// the map renders (NAV-3/4).
        /// </summary>
        private readonly List<ManeuverNode> _maneuverNodes = new();
        public IReadOnlyList<ManeuverNode> ManeuverNodes => _maneuverNodes;

        /// <summary>Replace the whole plan (server-authoritative), kept sorted by time.</summary>
        public void SetManeuverNodes(IEnumerable<ManeuverNode> nodes)
        {
            _maneuverNodes.Clear();
            _maneuverNodes.AddRange(nodes);
            _maneuverNodes.Sort((a, b) => a.GameTime.CompareTo(b.GameTime));
        }

        /// <summary>The earliest (next) node, or null — a compatibility read for
        /// single-node consumers (cockpit next-node marker, the pre-chaining wire
        /// snapshot field).</summary>
        public ManeuverNode? ManeuverNode => _maneuverNodes.Count > 0 ? _maneuverNodes[0] : (ManeuverNode?)null;

        /// <summary>
        /// Replicated propulsion telemetry (fuel/mass/Isp) for the cockpit HUD,
        /// stamped each tick from the engine/mass registries. Null while the
        /// vessel has no engines. Presentation telemetry, not authority.
        /// </summary>
        public VesselPropulsion? Propulsion { get; set; }

        /// <summary>
        /// Authoritative CommNet link status (COMMS-1), written by the server's
        /// <see cref="Comms.LinkStatusService"/> each evaluation tick and
        /// replicated. Gates networked capabilities in blackout (COMMS-2).
        /// Defaults to blackout until first evaluated.
        /// </summary>
        public Comms.LinkState Link { get; set; } = new(Comms.LinkStatus.Blackout, 0.0);

        /// <summary>
        /// Number of stages already fired on this vessel (PHYS-8). Indexes into
        /// the vessel's <see cref="StagingPlan"/>; the next staging command fires
        /// <c>Steps[StageIndex]</c> and advances this. 0 at launch.
        /// </summary>
        public int StageIndex { get; set; }

        /// <summary>
        /// True iff the vessel is propagated analytically (no bubble, no
        /// rigid body). Backwards-compatible read of
        /// <see cref="State"/>; kept as a property so every existing
        /// caller (warps, POI scanner, persistence, wire codec) compiles
        /// unchanged through the M1 VesselState migration.
        /// </summary>
        public bool OnRails => State == VesselState.OnRails;

        public Vessel(VesselId id, Orbit orbit)
        {
            Id = id;
            Orbit = orbit;
        }
    }
}