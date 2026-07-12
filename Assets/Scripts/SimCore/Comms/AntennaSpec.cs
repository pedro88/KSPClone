#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// A node's effective antenna (M4-T01, COMMS-1): how far it can reach, how
    /// much signal power it advertises, and whether it can *relay* (forward a
    /// link for other nodes) rather than only being an endpoint. Sourced from
    /// part data and aggregated per vessel; ground stations carry a fixed spec.
    /// Range/reachability logic itself lands in M4-T02.
    /// </summary>
    public readonly struct AntennaSpec
    {
        /// <summary>Nominal max range in metres at full power.</summary>
        public double MaxRangeMeters { get; }
        /// <summary>Power rating (relative); combines with the peer's for the range check (M4-T02).</summary>
        public double PowerRating { get; }
        /// <summary>True if this node can forward links for others, not just terminate one.</summary>
        public bool RelayCapable { get; }

        public AntennaSpec(double maxRangeMeters, double powerRating, bool relayCapable)
        {
            MaxRangeMeters = maxRangeMeters;
            PowerRating = powerRating;
            RelayCapable = relayCapable;
        }
    }
}
