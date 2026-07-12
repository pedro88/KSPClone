#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Client → server request to set/replace/clear a vessel's *maneuver-node
    /// plan* (M6-T04, node chaining, NAV-1/4). A proposal only: the server
    /// validates it via <see cref="ServerSimulation.SubmitManeuverNodes"/>
    /// (Navigator gate, future-time) and remains the sole author (NAV-2, NET-1).
    /// An empty <see cref="Nodes"/> requests a clear.
    /// </summary>
    public readonly struct SetManeuverNodeMessage
    {
        public VesselId VesselId { get; }
        public IReadOnlyList<ManeuverNode> Nodes { get; }

        public SetManeuverNodeMessage(VesselId vesselId, IReadOnlyList<ManeuverNode> nodes)
        {
            VesselId = vesselId;
            Nodes = nodes ?? System.Array.Empty<ManeuverNode>();
        }

        /// <summary>Convenience for a single-node plan (or a clear when null).</summary>
        public SetManeuverNodeMessage(VesselId vesselId, ManeuverNode? node)
            : this(vesselId, node is { } n ? new[] { n } : System.Array.Empty<ManeuverNode>())
        {
        }
    }
}
