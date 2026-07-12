#nullable enable annotations

using KSPClone.SimCore;

namespace KSPClone.Client
{
    /// <summary>
    /// Client-local maneuver-node draft (M6-T06, NAV-1). Holds an uncommitted
    /// node the map previews; committing sends it to the server, which is the
    /// sole author (NAV-2). A draft never touches authoritative state — it is a
    /// preview until <see cref="ClientNetPeer.SetManeuverNode"/> is called and
    /// the server replicates the accepted node back (Constitution Art. 7).
    ///
    /// The burn is stored as a lead time (seconds from "now") plus the three
    /// Δv components, so the draft stays valid as game-time advances; the node's
    /// absolute time is resolved at build/commit against the current game-time.
    /// </summary>
    public sealed class ClientNavModel
    {
        public bool HasDraft { get; private set; }
        public double LeadSeconds { get; set; } = 300.0;
        public double ProgradeMps { get; set; }
        public double NormalMps { get; set; }
        public double RadialOutMps { get; set; }

        public double TotalDvMps => new ManeuverNode(0, ProgradeMps, NormalMps, RadialOutMps).TotalDvMps;

        public void Nudge(double prograde, double normal, double radialOut, double lead)
        {
            HasDraft = true;
            ProgradeMps += prograde;
            NormalMps += normal;
            RadialOutMps += radialOut;
            LeadSeconds = System.Math.Max(1.0, LeadSeconds + lead);
        }

        /// <summary>Set the draft directly (e.g. from a computed transfer).</summary>
        public void SetDraft(double leadSeconds, double progradeMps, double normalMps = 0.0, double radialOutMps = 0.0)
        {
            HasDraft = true;
            LeadSeconds = System.Math.Max(1.0, leadSeconds);
            ProgradeMps = progradeMps;
            NormalMps = normalMps;
            RadialOutMps = radialOutMps;
        }

        public void Clear()
        {
            HasDraft = false;
            ProgradeMps = NormalMps = RadialOutMps = 0.0;
            LeadSeconds = 300.0;
        }

        /// <summary>The draft as an absolute-time node against the current game-time.</summary>
        public ManeuverNode Build(double nowGameTime) =>
            new(nowGameTime + LeadSeconds, ProgradeMps, NormalMps, RadialOutMps);
    }
}
