#nullable enable annotations

using System;
using KSPClone.Construction;
using KSPClone.SimCore;

namespace KSPClone.Launch
{
    /// <summary>What a launch produced, for callers/tests.</summary>
    public readonly struct LaunchResult
    {
        public Vessel Vessel { get; }
        public int PartCount { get; }
        public double TotalMassKg { get; }
        public int EngineCount { get; }
        public LaunchResult(Vessel vessel, int partCount, double totalMassKg, int engineCount)
        {
            Vessel = vessel; PartCount = partCount; TotalMassKg = totalMassKg; EngineCount = engineCount;
        }
    }

    /// <summary>
    /// The one-way boundary from the design-time system into flight (M3-T08,
    /// BUILD-4, Constitution Art. 7). This is the <b>only</b> place the
    /// Construction and flight (SimCore) worlds meet: it reads an immutable
    /// snapshot of a <see cref="Design"/> and instantiates a new <see cref="Vessel"/>
    /// in the world, leaving the Design untouched. It lives in its own assembly
    /// that references both — neither SimCore nor Construction references the
    /// other.
    /// </summary>
    public static class LaunchInstantiator
    {
        /// <summary>
        /// Instantiate <paramref name="design"/> as a new Vessel at
        /// <paramref name="spawnOrbit"/> (the pad), registered in
        /// <paramref name="world"/> with its aggregate mass. The Vessel starts
        /// on-rails at the pad with unoccupied stations (occupancy is empty by
        /// default) and zero relative velocity; promotion to active-physics
        /// happens via the normal path when a player loads it. The source Design's
        /// tree and op seq are not modified.
        /// </summary>
        public static LaunchResult Launch(
            Design design, PartCatalog catalog, Orbit spawnOrbit,
            SimWorld world, VesselMassRegistry masses, VesselEngineRegistry engines = null,
            VesselStagingRegistry staging = null)
        {
            if (design is null) throw new ArgumentNullException(nameof(design));
            if (world is null) throw new ArgumentNullException(nameof(world));

            // Immutable snapshot so concurrent edits can't mutate this instantiation.
            var snapshot = design.Tree.Clone();

            // Pass 1: aggregate mass (dry + propellant), count parts, list engine
            // nodes + pool. Keep node identity so the staging plan can route each
            // engine to the stage it leaves with.
            double totalMass = 0.0;
            double propellantPool = 0.0;
            int partCount = 0;
            var engineNodes = new System.Collections.Generic.List<(NodeId nodeId, PartType type)>();
            foreach (var nodeId in snapshot.Subtree(snapshot.Root))
            {
                partCount++;
                if (!snapshot.TryGet(nodeId, out var node) || !catalog.TryGet(node.PartType, out var type))
                    continue;
                totalMass += type.DryMassKg + type.PropellantKg;
                propellantPool += type.PropellantKg;
                if (type.IsEngine) engineNodes.Add((nodeId, type));
            }

            // Pass 2: build engine modules, splitting the shared propellant pool
            // across engines *in proportion to each engine's mass flow* (thrust/Isp),
            // not evenly. This makes every engine burn out simultaneously, which is
            // exactly the assumption behind DesignStats' mass-flow-weighted effective
            // Isp — so the launched craft's Δv/TWR match what the VAB advertised (no
            // per-tank feed plumbing needed; real tank→engine routing is a later slice).
            // All engines thrust along the vessel +Y (matches the seed craft + the
            // +Y-up render/attitude convention, ADR-0019), mounted just below the CoM.
            double totalFlow = 0.0;
            foreach (var (_, type) in engineNodes)
                if (type.EngineIspS > 0.0) totalFlow += type.EngineThrustN / type.EngineIspS;

            var engineModules = new System.Collections.Generic.List<EngineModule>();
            var engineByNode = new System.Collections.Generic.Dictionary<NodeId, EngineModule>();
            foreach (var (nodeId, type) in engineNodes)
            {
                double flow = type.EngineIspS > 0.0 ? type.EngineThrustN / type.EngineIspS : 0.0;
                // Weight by mass flow; fall back to an even share if no engine has a
                // usable Isp (degenerate content) so the pool is never dropped.
                double share = totalFlow > 0.0 ? flow / totalFlow : 1.0 / engineNodes.Count;
                var module = new EngineModule(
                    name: type.Id.Value, thrustNewtons: type.EngineThrustN, ispSeconds: type.EngineIspS,
                    mountLocal: new Vector3d(0, -2, 0), thrustDirLocal: new Vector3d(0, 1, 0),
                    propellantKg: propellantPool * share);
                engineModules.Add(module);
                engineByNode[nodeId] = module;
            }

            var vessel = new Vessel(VesselId.New(), spawnOrbit);
            world.RegisterVessel(vessel);

            // Placeholder inertia (≈ solid body of this mass); real per-part
            // geometry arrives with the propulsion slice.
            var m = Math.Max(totalMass, 1.0);
            masses?.Set(vessel.Id, new RigidVesselMass(m, m, m, m));
            if (engines != null && engineModules.Count > 0)
                engines.Set(vessel.Id, engineModules);

            // Staging plan derived from the decoupler layout (PHYS-8).
            if (staging != null)
                staging.Set(vessel.Id, StagingPlanBuilder.Build(
                    snapshot, catalog,
                    n => engineByNode.TryGetValue(n, out var em) ? em : null));

            return new LaunchResult(vessel, partCount, totalMass, engineModules.Count);
        }
    }
}
