#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>One vessel row in the ground-control read-model (read-only).</summary>
    public readonly struct GroundControlVessel
    {
        public VesselId Id { get; }
        public VesselState State { get; }
        public Orbit Orbit { get; }
        public LinkState Link { get; }

        public GroundControlVessel(VesselId id, VesselState state, Orbit orbit, LinkState link)
        {
            Id = id; State = state; Orbit = orbit; Link = link;
        }
    }

    /// <summary>
    /// A one-way, read-only projection of world state for *ground control* mode
    /// (M4-T09, COMMS-5): the vessel list with orbital elements + link status,
    /// the CommNet node topology, and the active bonuses. It is a pure value
    /// type — no setters, no command DTOs — so it cannot mutate world state
    /// (M4-T10, COMMS-5): opening the view can never command physics.
    /// </summary>
    public sealed class GroundControlReadModel
    {
        public IReadOnlyList<GroundControlVessel> Vessels { get; }
        public IReadOnlyList<string> CommNetNodes { get; }
        public GroundControlBonus Bonus { get; }

        private GroundControlReadModel(
            IReadOnlyList<GroundControlVessel> vessels, IReadOnlyList<string> nodes, GroundControlBonus bonus)
        {
            Vessels = vessels; CommNetNodes = nodes; Bonus = bonus;
        }

        /// <summary>Assemble the projection from authoritative state (NET-1).</summary>
        public static GroundControlReadModel Build(SimWorld world, CommNetGraph graph, GroundControlAssignment assignment)
        {
            var vessels = new List<GroundControlVessel>(world.Vessels.Count);
            foreach (var v in world.Vessels.Values)
                vessels.Add(new GroundControlVessel(v.Id, v.State, v.Orbit, v.Link));

            var nodes = new List<string>(graph.Nodes.Count);
            foreach (var id in graph.Nodes.Keys) nodes.Add(id);

            return new GroundControlReadModel(vessels, nodes, GroundControlBonus.For(assignment));
        }
    }
}
