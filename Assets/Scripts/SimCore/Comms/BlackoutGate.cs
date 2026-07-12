#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// The networked capabilities a vessel loses in *blackout* (M4-T04,
    /// COMMS-2). Direct crew hand-flight (throttle/attitude/staging) is NOT in
    /// this set — it is never gated (Constitution Art. 5, COMMS-3).
    /// </summary>
    public enum NetworkedCapability
    {
        MapAssist,
        NodeCompute,
        CrossVesselTelemetry,
        ScienceTransmit,
        InGameComms,
    }

    /// <summary>
    /// The single chokepoint that disables a vessel's *networked capabilities*
    /// whenever it is in blackout (M4-T04, COMMS-2). Available ⇔ the vessel is
    /// linked. Every networked consumer (maneuver-node compute, map-assist,
    /// cross-vessel telemetry, science transmit, in-game comms) asks here before
    /// acting; the crew's direct-input path must never consult it (COMMS-3).
    /// </summary>
    public sealed class BlackoutGate
    {
        private readonly LinkStatusService _links;

        public BlackoutGate(LinkStatusService links) => _links = links;

        /// <summary>True if <paramref name="capability"/> is usable on this
        /// vessel right now — i.e. it is linked. All capabilities gate alike for
        /// now; the enum lets consumers differentiate later.</summary>
        public bool IsAvailable(VesselId vesselId, NetworkedCapability capability) =>
            _links.IsLinked(vesselId);
    }
}
