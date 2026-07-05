#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore
{
    /// <summary>
    /// A flight-time staging plan for one vessel: the ordered sequence of stages
    /// that fire when the Engineer triggers staging (PHYS-8). Derived from the
    /// launched Design's part tree at instantiation and stored per vessel — the
    /// tree itself is never retained at flight time (Constitution Art. 7). Steps
    /// are in fire order: index 0 is the bottom-most stage (KSP convention —
    /// spent boosters drop first).
    ///
    /// This is pure flight-time data: it names masses and <see cref="EngineModule"/>s,
    /// never Construction types, so it lives in SimCore alongside the physics it feeds.
    /// </summary>
    public sealed class StagingPlan
    {
        public IReadOnlyList<StageStep> Steps { get; }

        public StagingPlan(IReadOnlyList<StageStep> steps) => Steps = steps;

        public static readonly StagingPlan Empty = new(System.Array.Empty<StageStep>());
    }

    /// <summary>
    /// One stage in a <see cref="StagingPlan"/>: the mass that separates when it
    /// fires and the engines that leave with it (their live propellant travels
    /// with the jettisoned stage).
    /// </summary>
    public sealed class StageStep
    {
        public double JettisonMassKg { get; }
        public IReadOnlyList<EngineModule> Engines { get; }

        public StageStep(double jettisonMassKg, IReadOnlyList<EngineModule> engines)
        {
            JettisonMassKg = jettisonMassKg;
            Engines = engines;
        }
    }

    /// <summary>
    /// Staging plans keyed by vessel id. Populated by the launch boundary
    /// (BUILD-4) and consumed by <see cref="StagingController"/>. A vessel with
    /// no entry simply cannot stage.
    /// </summary>
    public sealed class VesselStagingRegistry
    {
        private readonly Dictionary<VesselId, StagingPlan> _byVessel = new();

        public StagingPlan? Get(VesselId id) => _byVessel.TryGetValue(id, out var p) ? p : null;

        public void Set(VesselId id, StagingPlan plan) => _byVessel[id] = plan;

        public void Clear(VesselId id) => _byVessel.Remove(id);
    }
}
