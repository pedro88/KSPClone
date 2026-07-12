#nullable enable annotations

using System;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Emitted when a vessel stages: the original vessel keeps its id and its
    /// crew (it is the upper stage, still carrying the command pod) while a new
    /// vessel carries away the spent lower stage. Clients reconcile by keeping
    /// the remaining vessel and spawning the jettisoned one.
    /// </summary>
    public readonly struct VesselStagedEvent
    {
        public VesselId RemainingVesselId { get; }
        public VesselId JettisonedVesselId { get; }
        public double RemainingMassKg { get; }
        public double JettisonedMassKg { get; }

        public VesselStagedEvent(VesselId remaining, VesselId jettisoned, double remainingMassKg, double jettisonedMassKg)
        {
            RemainingVesselId = remaining;
            JettisonedVesselId = jettisoned;
            RemainingMassKg = remainingMassKg;
            JettisonedMassKg = jettisonedMassKg;
        }
    }

    /// <summary>
    /// Fires the next stage of a vessel (PHYS-8) — the inverse of
    /// <see cref="DockingMerger"/>. It splits one rigid vessel into two within the
    /// same physics bubble at the current stage boundary of the vessel's
    /// <see cref="StagingPlan"/>:
    ///
    ///  - the original vessel (with the pod + everything above the boundary)
    ///    keeps its id, crew, and control; it loses the stage's mass + engines;
    ///  - a new vessel carries away the jettisoned stage's mass + engines;
    ///  - a separation impulse pushes them apart along the stack axis, applied
    ///    equal-and-opposite so total linear momentum is conserved.
    ///
    /// Both land in the same bubble; the next clustering pass keeps them together
    /// until they drift apart. No authority transfers between machines.
    /// </summary>
    public sealed class StagingController
    {
        /// <summary>Relative separation speed imparted between the two stages (m/s).</summary>
        public const double SeparationSpeedMps = 2.5;

        public event Action<VesselStagedEvent>? VesselStaged;

        private readonly SimWorld _world;
        private readonly BubbleRegistry _registry;
        private readonly VesselMassRegistry _masses;
        private readonly VesselEngineRegistry _engines;
        private readonly VesselStagingRegistry _plans;

        public StagingController(SimWorld world, BubbleRegistry registry,
            VesselMassRegistry masses, VesselEngineRegistry engines, VesselStagingRegistry plans)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _masses = masses ?? throw new ArgumentNullException(nameof(masses));
            _engines = engines ?? throw new ArgumentNullException(nameof(engines));
            _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        }

        /// <summary>
        /// Fire the vessel's next stage. Returns false if the vessel is unknown,
        /// not active-physics, not in a bubble, has no plan, or has already fired
        /// every stage.
        /// </summary>
        public bool FireStage(VesselId vesselId)
        {
            if (!_world.Vessels.TryGetValue(vesselId, out var vessel)) return false;
            if (vessel.State != VesselState.ActivePhysics) return false;
            if (vessel.BubbleId is not { } bid || !_registry.TryGet(bid, out var bubble)) return false;

            var plan = _plans.Get(vesselId);
            if (plan is null || vessel.StageIndex >= plan.Steps.Count) return false;

            var massEntry = _masses.Get(vesselId);
            if (massEntry is null) return false;

            var step = plan.Steps[vessel.StageIndex];
            double totalMass = massEntry.MassKg;
            // Keep at least 1 kg on each side so momentum/impulse divisions stay finite.
            double jettMass = Math.Min(step.JettisonMassKg, totalMass - 1.0);
            vessel.StageIndex++;
            if (jettMass <= 0.0)
                return false; // nothing to separate (e.g. a bare decoupler on a spent craft)

            double remainMass = totalMass - jettMass;

            // Separation axis = the vessel's local +Y (thrust axis, ADR-0019) in
            // world space. Upper stage goes +axis, spent stage −axis.
            var axis = vessel.CachedOrientation is { } q
                ? q.Rotate(new Vector3d(0, 1, 0))
                : new Vector3d(0, 1, 0);

            var vBase = vessel.CachedWorldVelocity ?? Vector3d.Zero;
            // Equal-and-opposite impulse J = μ·Δv gives a fixed relative speed.
            double reducedMass = remainMass * jettMass / (remainMass + jettMass);
            double impulse = reducedMass * SeparationSpeedMps;
            var remainDv = axis * (impulse / remainMass);
            var jettDv = axis * (-(impulse / jettMass));

            // New vessel for the jettisoned stage: same pose/spin, same bubble.
            var jettisoned = new Vessel(VesselId.New(), vessel.Orbit)
            {
                State = VesselState.ActivePhysics,
                BubbleId = bid,
                CachedWorldPosition = vessel.CachedWorldPosition,
                CachedWorldVelocity = vBase + jettDv,
                CachedLocalPosition = vessel.CachedLocalPosition,
                CachedLocalVelocity = vessel.CachedLocalVelocity is { } lv ? lv + jettDv : jettDv,
                CachedOrientation = vessel.CachedOrientation,
                CachedAngularVelocity = vessel.CachedAngularVelocity,
                VesselClockSeconds = vessel.VesselClockSeconds
            };
            _world.RegisterVessel(jettisoned);
            bubble.Add(jettisoned.Id);

            // Split mass + inertia (inertia scaled by mass share — the crude
            // point-mass model used elsewhere until per-part tensors land).
            double ratioJett = jettMass / totalMass;
            double ratioRemain = remainMass / totalMass;
            _masses.Set(jettisoned.Id, new RigidVesselMass(
                jettMass,
                massEntry.InertiaPrincipalX * ratioJett,
                massEntry.InertiaPrincipalY * ratioJett,
                massEntry.InertiaPrincipalZ * ratioJett));
            massEntry.MassKg = remainMass;
            massEntry.InertiaPrincipalX *= ratioRemain;
            massEntry.InertiaPrincipalY *= ratioRemain;
            massEntry.InertiaPrincipalZ *= ratioRemain;

            // Move the stage's engines (with their live propellant) to the
            // jettisoned vessel; the original keeps the rest.
            if (step.Engines.Count > 0)
            {
                var remaining = new System.Collections.Generic.List<EngineModule>();
                var current = _engines.EnginesFor(vesselId);
                if (current != null)
                    foreach (var e in current)
                        if (!Contains(step.Engines, e)) remaining.Add(e);
                _engines.Set(vesselId, remaining);
                _engines.Set(jettisoned.Id, step.Engines);
            }

            vessel.CachedWorldVelocity = vBase + remainDv;
            if (vessel.CachedLocalVelocity is { } rlv) vessel.CachedLocalVelocity = rlv + remainDv;

            VesselStaged?.Invoke(new VesselStagedEvent(vessel.Id, jettisoned.Id, remainMass, jettMass));
            return true;
        }

        private static bool Contains(System.Collections.Generic.IReadOnlyList<EngineModule> list, EngineModule e)
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], e)) return true;
            return false;
        }
    }
}
