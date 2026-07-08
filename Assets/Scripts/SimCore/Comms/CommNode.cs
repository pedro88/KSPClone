#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>What a <see cref="CommNode"/> represents in the CommNet.</summary>
    public enum CommNodeKind
    {
        /// <summary>Always-on surface station on the home body.</summary>
        GroundStation,
        /// <summary>A vessel that can forward links for others.</summary>
        RelayVessel,
        /// <summary>A vessel that can only terminate a link (no relay).</summary>
        EndpointVessel,
    }

    /// <summary>
    /// One node in the CommNet at one evaluation tick (M4-T01, COMMS-1): its
    /// stable id, kind, world-frame position (resolved from the on-rails
    /// propagator or the active-physics transform), and effective antenna. Edges
    /// between nodes are computed in M4-T02.
    /// </summary>
    public sealed class CommNode
    {
        public string Id { get; }
        public CommNodeKind Kind { get; }
        public Vector3d WorldPosition { get; }
        public AntennaSpec Antenna { get; }
        /// <summary>The vessel this node is, for vessel nodes; null for ground stations.</summary>
        public VesselId? VesselId { get; }

        public CommNode(string id, CommNodeKind kind, Vector3d worldPosition, AntennaSpec antenna, VesselId? vesselId)
        {
            Id = id;
            Kind = kind;
            WorldPosition = worldPosition;
            Antenna = antenna;
            VesselId = vesselId;
        }

        public bool IsRelay => Kind == CommNodeKind.GroundStation || Kind == CommNodeKind.RelayVessel;
    }
}
