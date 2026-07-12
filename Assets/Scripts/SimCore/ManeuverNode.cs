#nullable enable annotations

using System;

namespace KSPClone.SimCore
{
    /// <summary>
    /// A planned burn: Δv expressed in the local orbital frame at
    /// <see cref="GameTime"/> (prograde = velocity direction, normal = orbit
    /// plane normal, radial = outward). Applying it yields the post-burn orbit.
    ///
    /// Authoritative navigation state owned by the Navigator station (NAV-1/2,
    /// CREW-1); a vessel carries at most one via <see cref="Vessel.ManeuverNode"/>.
    /// Lives in SimCore (not KSPClone.Navigation) so the authoritative
    /// <see cref="Vessel"/> can hold it — SimCore already owns the
    /// <see cref="KeplerPropagator"/> / <see cref="StateVectorToOrbit"/> that
    /// <see cref="Apply"/> needs. The KSPClone.Navigation assembly reuses this
    /// type for prediction/preview.
    /// </summary>
    public readonly struct ManeuverNode
    {
        public readonly double GameTime;
        public readonly double ProgradeMps;
        public readonly double NormalMps;
        public readonly double RadialOutMps;

        public ManeuverNode(double gameTime, double progradeMps, double normalMps = 0.0, double radialOutMps = 0.0)
        {
            GameTime = gameTime; ProgradeMps = progradeMps;
            NormalMps = normalMps; RadialOutMps = radialOutMps;
        }

        public double TotalDvMps =>
            Math.Sqrt(ProgradeMps * ProgradeMps + NormalMps * NormalMps + RadialOutMps * RadialOutMps);

        /// <summary>Impulsive burn: state at node time + Δv, rebuilt as an orbit.</summary>
        public Orbit Apply(Orbit orbit, BodyRegistry registry)
        {
            var (pos, vel) = KeplerPropagator.StateAt(orbit, GameTime, registry);
            var prograde = vel.Normalized();
            var normal = Vector3d.Cross(pos, vel).Normalized();
            var radial = Vector3d.Cross(normal, prograde); // completes the RH frame, ~outward

            var newVel = vel + prograde * ProgradeMps + normal * NormalMps + radial * RadialOutMps;
            var mu = registry.Get(orbit.ParentBody).GravParameterMu;
            return StateVectorToOrbit.Convert(pos, newVel, mu, GameTime, orbit.ParentBody);
        }
    }
}
