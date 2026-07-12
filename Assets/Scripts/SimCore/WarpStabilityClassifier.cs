#nullable enable annotations

using System;

namespace KSPClone.SimCore
{
    /// <summary>Why a vessel can or cannot be *warp-held* (TIME-8, ADR-0023).
    /// <see cref="Stable"/> is the only auto-railable verdict.</summary>
    public enum WarpStability
    {
        /// <summary>Coasting in a stable orbit, or at rest on a surface — auto-railable.</summary>
        Stable,
        /// <summary>An engine is firing; a burn must not be fast-forwarded.</summary>
        Thrusting,
        /// <summary>Under atmospheric forces; not analytically propagable.</summary>
        InAtmosphere,
        /// <summary>Sub-surface / hyperbolic / otherwise not a faithful conic at rest.</summary>
        Unstable
    }

    /// <summary>
    /// Decides whether an active-physics vessel can be placed on-rails for the
    /// duration of a warp (a *warp-hold*), and — unlike <see cref="WarpSafeEvaluator"/>
    /// — does so <b>regardless of occupancy</b> (TIME-8, ADR-0023). A crewed vessel
    /// that is coasting or landed can still warp; only a genuinely unstable one
    /// blocks it. Pure/deterministic (no engine refs). The <c>isLanded</c> out
    /// distinguishes the landed case, which WH-T04 holds at a fixed body-relative
    /// offset (a Kepler fit of its ~zero velocity would sink it — Art. 4).
    /// </summary>
    public sealed class WarpStabilityClassifier
    {
        // A vessel counts as "landed" when it sits within this altitude of the
        // surface with near-zero body-relative speed (bodies aren't rotated
        // positionally, so a resting craft's relative velocity is ~0).
        private const double LandedAltitudeMeters = 500.0;
        private const double LandedSpeedMps = 100.0;

        public WarpStability Classify(Vessel vessel, BodyRegistry bodies, double gameTime, bool underAtmosphere)
            => Classify(vessel, bodies, gameTime, underAtmosphere, out _);

        public WarpStability Classify(Vessel vessel, BodyRegistry bodies, double gameTime,
            bool underAtmosphere, out bool isLanded)
        {
            isLanded = false;
            if (vessel is null) return WarpStability.Unstable;
            if (vessel.ThrustActive) return WarpStability.Thrusting;
            if (underAtmosphere) return WarpStability.InAtmosphere;
            // Already analytic: trivially holdable.
            if (vessel.State == VesselState.OnRails) return WarpStability.Stable;

            if (!vessel.CachedWorldPosition.HasValue || !vessel.CachedWorldVelocity.HasValue)
                return WarpStability.Unstable;
            var parent = vessel.Orbit.ParentBody;
            if (!bodies.TryGet(parent, out var body)) return WarpStability.Unstable;

            var parentPos = bodies.WorldPositionOf(parent, gameTime);
            var parentVel = ParentWorldVelocity(bodies, body, gameTime);
            var relPos = vessel.CachedWorldPosition.Value - parentPos;
            var relVel = vessel.CachedWorldVelocity.Value - parentVel;

            double altitude = relPos.Length - body.Radius;
            double speed = relVel.Length;

            // Landed / at rest on the surface: hold at a fixed offset (WH-T04),
            // not a Kepler orbit (whose periapsis would be sub-surface).
            if (altitude <= LandedAltitudeMeters && speed <= LandedSpeedMps)
            {
                isLanded = true;
                return WarpStability.Stable;
            }

            // Otherwise it must be a genuine elliptic orbit whose periapsis clears
            // the surface — a faithful closed-form path to rail on.
            try
            {
                var orbit = StateVectorToOrbit.Convert(relPos, relVel, body.GravParameterMu, gameTime, parent);
                if (orbit.Eccentricity >= 1.0) return WarpStability.Unstable; // escape/hyperbolic
                double periapsis = orbit.SemiMajorAxis * (1.0 - orbit.Eccentricity);
                return periapsis > body.Radius ? WarpStability.Stable : WarpStability.Unstable;
            }
            catch (Exception)
            {
                return WarpStability.Unstable; // radial/parabolic fit failure
            }
        }

        // World velocity of a body (its orbital motion); root/origin is zero.
        private static Vector3d ParentWorldVelocity(BodyRegistry bodies, CelestialBody body, double gameTime)
        {
            if (body.OrbitAroundParent is null) return Vector3d.Zero;
            var (_, _, _, worldVel) = KeplerPropagator.WorldFrameStateAt(body.OrbitAroundParent, gameTime, bodies);
            return worldVel;
        }
    }
}
