#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// The program-wide bonuses ground-control staffing grants (COMMS-6,
    /// ADR-0022). Presence-based, not stacked per head: active whenever ≥1 player
    /// is assigned, baseline otherwise. Only <see cref="AntennaMarginBonus"/> has
    /// a live consumer today (the link margin, M4-T02/T03); the others are the
    /// spec'd contract awaiting their subsystems (telemetry cadence, a scan-noise
    /// model, and PROG science in M5).
    /// </summary>
    public readonly struct GroundControlBonus
    {
        /// <summary>Telemetry/map refresh multiplier (>1 when active). [pending consumer]</summary>
        public double TelemetryRefreshMultiplier { get; }
        /// <summary>Maneuver-node/scan noise factor (&lt;1 = tighter, when active). [pending consumer]</summary>
        public double NodeAssistNoiseFactor { get; }
        /// <summary>Added link margin for program vessels (the ground "listens harder"). [live]</summary>
        public double AntennaMarginBonus { get; }
        /// <summary>Science multiplier (>1 when active). [pending PROG/M5]</summary>
        public double ScienceMultiplier { get; }

        public GroundControlBonus(double telemetryRefresh, double nodeAssistNoise, double antennaMargin, double science)
        {
            TelemetryRefreshMultiplier = telemetryRefresh;
            NodeAssistNoiseFactor = nodeAssistNoise;
            AntennaMarginBonus = antennaMargin;
            ScienceMultiplier = science;
        }

        /// <summary>No assignee: everything neutral.</summary>
        public static readonly GroundControlBonus Baseline = new(1.0, 1.0, 0.0, 1.0);
        /// <summary>≥1 assignee: the COMMS-6 bonus set.</summary>
        public static readonly GroundControlBonus Active = new(1.5, 0.5, 0.2, 1.1);

        public static GroundControlBonus For(GroundControlAssignment assignment) =>
            assignment.AnyAssigned ? Active : Baseline;
    }
}
