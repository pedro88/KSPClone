#nullable enable annotations

namespace KSPClone.SimCore
{
    /// <summary>
    /// Client → server request to set, replace, or clear a vessel's *maneuver
    /// node* (M6-T04, NAV-4). A proposal only: the server validates it via
    /// <see cref="ServerSimulation.SubmitManeuverNode"/> (Navigator gate,
    /// future-time) and remains the sole author (NAV-2, NET-1). A null
    /// <see cref="Node"/> requests a clear.
    /// </summary>
    public readonly struct SetManeuverNodeMessage
    {
        public VesselId VesselId { get; }
        public ManeuverNode? Node { get; }

        public SetManeuverNodeMessage(VesselId vesselId, ManeuverNode? node)
        {
            VesselId = vesselId;
            Node = node;
        }
    }
}
