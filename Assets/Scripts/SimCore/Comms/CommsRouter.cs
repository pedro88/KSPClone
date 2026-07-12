#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>An opaque in-game-comms frame (M4-T07). Voice payload is opaque
    /// to the router — it only decides who can hear whom, not what is said.</summary>
    public readonly struct VoiceFrame
    {
        public byte[] Payload { get; }
        public long Seq { get; }
        public VoiceFrame(byte[] payload, long seq) { Payload = payload; Seq = seq; }
    }

    /// <summary>
    /// Server-authoritative in-game-comms routing (M4-T07, COMMS-2): a frame from
    /// one vessel reaches another only when a CommNet path exists between them
    /// AND both endpoints pass the blackout gate for <see cref="NetworkedCapability.InGameComms"/>.
    /// A sender in blackout delivers to no one (dropped, "no signal" — never
    /// queued-forever, Art. 4). The voice payload is opaque; only reachability +
    /// gating decide recipients (NET-1: clients never self-authorize delivery).
    ///
    /// Reachability model for the home-station network: two vessels can talk iff
    /// both are linked (the ground network relays between them). This reuses the
    /// same link the gate consults, so no separate path search is needed here.
    /// </summary>
    public sealed class CommsRouter
    {
        private readonly BlackoutGate _gate;

        public CommsRouter(BlackoutGate gate) => _gate = gate;

        /// <summary>
        /// The vessels that should receive a frame sent from <paramref name="from"/>,
        /// out of <paramref name="candidates"/>: none if the sender is gated out;
        /// otherwise every other candidate that also passes the InGameComms gate.
        /// </summary>
        public IReadOnlyList<VesselId> Recipients(VesselId from, IEnumerable<VesselId> candidates)
        {
            var result = new List<VesselId>();
            if (!_gate.IsAvailable(from, NetworkedCapability.InGameComms))
                return result; // sender in blackout -> dropped

            foreach (var c in candidates)
            {
                if (c.Equals(from)) continue;
                if (_gate.IsAvailable(c, NetworkedCapability.InGameComms))
                    result.Add(c);
            }
            return result;
        }

        /// <summary>True if a frame from <paramref name="from"/> is deliverable to
        /// <paramref name="to"/> right now (both pass the gate).</summary>
        public bool CanDeliver(VesselId from, VesselId to) =>
            _gate.IsAvailable(from, NetworkedCapability.InGameComms) &&
            _gate.IsAvailable(to, NetworkedCapability.InGameComms);
    }
}
