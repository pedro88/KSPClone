#nullable enable annotations

using System.Collections.Generic;
using KSPClone.SimCore;

namespace KSPClone.Navigation
{
    /// <summary>
    /// Closed-form navigation queries over authoritative vessel state (M6-T02,
    /// NAV-3, ORBIT-2). One computation path for a vessel's *planned trajectory*
    /// so the POI scan (M6-T03) and the client map (M6-T05) agree by
    /// construction rather than each re-deriving the prediction.
    ///
    /// Pure and closed-form (no step integration) so it is valid under on-rails
    /// warp — but it is a query, not a per-tick pass; call it from the POI scan
    /// cadence and the map, not every 60 Hz physics tick.
    ///
    /// Hyperbolic cutoff: inherited from <see cref="TrajectoryPredictor"/> —
    /// the walk stops at a transition whose new-frame conic is hyperbolic
    /// (<see cref="StateVectorToOrbit"/> is elliptic-only). Real hyperbolic
    /// intercepts are the documented follow-up.
    /// </summary>
    public static class NavigationService
    {
        /// <summary>
        /// The vessel's *planned trajectory*: if it carries a *maneuver node*,
        /// the patched-conics path that applying the node produces, predicted
        /// forward from the node time; otherwise the current orbit predicted
        /// forward from <paramref name="fromGameTime"/>.
        /// </summary>
        public static IReadOnlyList<ConicSegment> PlannedTrajectory(
            Vessel vessel, BodyRegistry registry, double fromGameTime, double horizonSeconds)
        {
            if (vessel.ManeuverNode is ManeuverNode node)
            {
                var postBurn = node.Apply(vessel.Orbit, registry);
                return TrajectoryPredictor.Predict(postBurn, registry, node.GameTime, horizonSeconds);
            }
            return TrajectoryPredictor.Predict(vessel.Orbit, registry, fromGameTime, horizonSeconds);
        }
    }
}
