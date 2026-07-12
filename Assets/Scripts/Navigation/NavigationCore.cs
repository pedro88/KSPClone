#nullable enable annotations

using System;
using System.Collections.Generic;
using KSPClone.SimCore;

namespace KSPClone.Navigation
{
    /// <summary>
    /// Engine-free navigation domain for the map view and the Navigator
    /// station: orbit polylines, manoeuvre nodes, patched-conics trajectory
    /// prediction across SOI boundaries, and interplanetary transfer windows.
    /// Pure math over SimCore types — unit-testable outside Unity, rendered
    /// by the client (MapViewRenderer).
    /// </summary>
    public static class OrbitSampler
    {
        /// <summary>
        /// Samples a closed (elliptic) orbit as parent-relative positions,
        /// uniform in eccentric anomaly so points bunch near periapsis where
        /// curvature is highest. First point repeats at the end to close the
        /// loop for line rendering.
        /// </summary>
        public static Vector3d[] SampleClosed(Orbit orbit, BodyRegistry registry, int samples = 96)
        {
            if (orbit.Eccentricity >= 1.0)
                throw new ArgumentException("SampleClosed is for elliptic orbits (e < 1)");
            var mu = registry.Get(orbit.ParentBody).GravParameterMu;
            double period = orbit.Period(mu);

            var pts = new Vector3d[samples + 1];
            for (int i = 0; i < samples; i++)
            {
                // uniform E -> time via Kepler's equation, then reuse the propagator.
                double E = 2.0 * Math.PI * i / samples;
                double M = E - orbit.Eccentricity * Math.Sin(E);
                double t = orbit.EpochGameTime + (M - orbit.MeanAnomalyAtEpoch) / orbit.MeanMotion(mu);
                var (pos, _) = KeplerPropagator.StateAt(orbit, t, registry);
                pts[i] = pos;
            }
            pts[samples] = pts[0];
            return pts;
        }
    }

    /// <summary>
    /// Ascending / descending nodes of an orbit — the two points where it crosses
    /// its parent's reference (equatorial) plane (NAV-8). Pure geometry: the node
    /// positions are fixed on the ellipse (independent of where the vessel is), so
    /// the map can mark them as plane-change aids. Undefined for a near-equatorial
    /// orbit, where the whole orbit lies in the reference plane.
    /// </summary>
    public static class OrbitNodes
    {
        // Below this inclination (rad, ~0.06°) the line of nodes is ill-defined.
        public const double EquatorialEpsilon = 1e-3;

        public static bool HasDistinctNodes(Orbit o) =>
            o.Eccentricity < 1.0 && o.Inclination > EquatorialEpsilon && o.Inclination < Math.PI - EquatorialEpsilon;

        /// <summary>Parent-relative positions of the ascending and descending nodes.
        /// The ascending node is at true anomaly ν = −ω, the descending at ν = π − ω
        /// (argument of latitude u = ω + ν = 0 / π at the reference-plane crossings).</summary>
        public static (Vector3d ascending, Vector3d descending) NodePositions(Orbit o, BodyRegistry registry)
        {
            double mu = registry.Get(o.ParentBody).GravParameterMu;
            var an = PositionAtTrueAnomaly(o, registry, mu, Wrap2Pi(-o.ArgumentOfPeriapsis));
            var dn = PositionAtTrueAnomaly(o, registry, mu, Wrap2Pi(Math.PI - o.ArgumentOfPeriapsis));
            return (an, dn);
        }

        // Convert a true anomaly to a game-time on the orbit (any epoch that yields
        // it — the shape is time-invariant) and reuse the propagator for position.
        private static Vector3d PositionAtTrueAnomaly(Orbit o, BodyRegistry reg, double mu, double nu)
        {
            double e = o.Eccentricity;
            double eAnom = 2.0 * Math.Atan2(Math.Sqrt(1.0 - e) * Math.Sin(nu / 2.0),
                                            Math.Sqrt(1.0 + e) * Math.Cos(nu / 2.0));
            double m = eAnom - e * Math.Sin(eAnom);
            double t = o.EpochGameTime + (m - o.MeanAnomalyAtEpoch) / o.MeanMotion(mu);
            var (pos, _) = KeplerPropagator.StateAt(o, t, reg);
            return pos;
        }

        private static double Wrap2Pi(double a)
        {
            a %= 2.0 * Math.PI;
            return a < 0.0 ? a + 2.0 * Math.PI : a;
        }
    }

    // ManeuverNode moved to KSPClone.SimCore (Assets/Scripts/SimCore/ManeuverNode.cs)
    // so the authoritative Vessel can hold it (M6-T01, NAV-1/2). It is reused
    // here via `using KSPClone.SimCore;` for prediction/preview.

    public enum SegmentEnd : byte { Horizon, SoiExit, SoiEntry }

    /// <summary>One conic arc of a predicted trajectory, valid on [StartTime, EndTime].</summary>
    public readonly struct ConicSegment
    {
        public readonly Orbit Orbit;
        public readonly double StartTime;
        public readonly double EndTime;
        public readonly SegmentEnd End;
        /// <summary>Body whose SOI is entered when <see cref="End"/> is SoiEntry.</summary>
        public readonly CelestialBodyId? EnteredBody;

        public ConicSegment(Orbit orbit, double startTime, double endTime, SegmentEnd end, CelestialBodyId? entered = null)
        { Orbit = orbit; StartTime = startTime; EndTime = endTime; End = end; EnteredBody = entered; }
    }

    /// <summary>
    /// Patched-conics forward prediction: walks an orbit through SOI exits
    /// (into the parent's parent) and SOI entries (into a child body whose
    /// sphere the path crosses), rebuilding the conic in each new frame.
    /// Coarse scan + bisection, same tolerances as <see cref="SoiScanner"/>.
    /// </summary>
    public static class TrajectoryPredictor
    {
        public const int MaxSegments = 4;
        private const double CoarseStepSeconds = 60.0;
        private const double BisectTolSeconds = SoiScanner.BisectionToleranceSeconds;

        public static IReadOnlyList<ConicSegment> Predict(
            Orbit start, BodyRegistry registry, double fromGameTime, double horizonSeconds)
        {
            var segments = new List<ConicSegment>(MaxSegments);
            var orbit = start;
            double t = fromGameTime;
            double deadline = fromGameTime + horizonSeconds;

            while (segments.Count < MaxSegments)
            {
                if (!TryFindTransition(orbit, registry, t, deadline, out var when, out var end, out var body))
                {
                    segments.Add(new ConicSegment(orbit, t, deadline, SegmentEnd.Horizon));
                    break;
                }

                segments.Add(new ConicSegment(orbit, t, when, end, body));

                // Re-express the state in the next frame and rebuild the conic.
                var (pos, vel) = KeplerPropagator.StateAt(orbit, when, registry);
                CelestialBodyId nextParent;
                Vector3d relPos, relVel;
                if (end == SegmentEnd.SoiExit)
                {
                    var parent = registry.Get(orbit.ParentBody);
                    nextParent = parent.ParentId ?? CelestialBodyId.Root;
                    var (pPos, pVel) = BodyState(orbit.ParentBody, registry, when);
                    relPos = pos + pPos; relVel = vel + pVel;
                }
                else
                {
                    nextParent = body!.Value;
                    var (bPos, bVel) = BodyState(nextParent, registry, when);
                    relPos = pos - bPos; relVel = vel - bVel;
                }

                var mu = registry.Get(nextParent).GravParameterMu;
                // M0 scope: StateVectorToOrbit is elliptic-only. Encounters at
                // transfer speed are hyperbolic in the new frame — stop the
                // prediction at the transition (the map still shows the
                // encounter marker). Hyperbolic conics are the documented
                // follow-up (see PR notes / OrbitalMechanics reference).
                double specificEnergy = relVel.LengthSquared / 2.0 - mu / relPos.Length;
                if (specificEnergy >= 0.0) break;
                orbit = StateVectorToOrbit.Convert(relPos, relVel, mu, when, nextParent);
                t = when;
            }
            return segments;
        }

        /// <summary>Parent-relative state of a body (position + velocity from its own orbit).</summary>
        private static (Vector3d pos, Vector3d vel) BodyState(CelestialBodyId id, BodyRegistry registry, double t)
        {
            var body = registry.Get(id);
            if (body.OrbitAroundParent is not Orbit o) return (Vector3d.Zero, Vector3d.Zero);
            return KeplerPropagator.StateAt(o, t, registry);
        }

        private static bool TryFindTransition(
            Orbit orbit, BodyRegistry registry, double from, double deadline,
            out double when, out SegmentEnd end, out CelestialBodyId? entered)
        {
            when = 0; end = SegmentEnd.Horizon; entered = null;
            var parent = registry.Get(orbit.ParentBody);
            double soi = parent.SoiRadius;

            // Children of the current parent whose SOI we might enter.
            var children = new List<CelestialBody>();
            foreach (var b in registry.Bodies.Values)
                if (b.ParentId == orbit.ParentBody && b.OrbitAroundParent is not null)
                    children.Add(b);

            double Signed(double t)
            {
                var (pos, _) = KeplerPropagator.StateAt(orbit, t, registry);
                // positive when a transition condition is met
                double exit = pos.Length - soi;
                double entry = double.NegativeInfinity;
                foreach (var c in children)
                {
                    var (cPos, _) = BodyState(c.Id, registry, t);
                    entry = Math.Max(entry, c.SoiRadius - (pos - cPos).Length);
                }
                return Math.Max(exit, entry);
            }

            double prev = from;
            if (Signed(from) > 0) return false; // already transitioning; let the sim resolve it
            for (double t = from + CoarseStepSeconds; t <= deadline; t += CoarseStepSeconds)
            {
                if (Signed(t) <= 0) { prev = t; continue; }
                double lo = prev, hi = t;
                for (int i = 0; i < SoiScanner.BisectionMaxIters && hi - lo > BisectTolSeconds; i++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (Signed(mid) > 0) hi = mid; else lo = mid;
                }
                when = hi;

                // Classify: exit or which child's SOI.
                var (pos, _) = KeplerPropagator.StateAt(orbit, when, registry);
                if (pos.Length - soi >= 0) { end = SegmentEnd.SoiExit; return true; }
                foreach (var c in children)
                {
                    var (cPos, _) = BodyState(c.Id, registry, when);
                    if (c.SoiRadius - (pos - cPos).Length >= 0)
                    { end = SegmentEnd.SoiEntry; entered = c.Id; return true; }
                }
                return true; // numerically on the edge: report as exit at worst
            }
            return false;
        }
    }

    /// <summary>
    /// Hohmann transfer estimate between two bodies orbiting the same parent
    /// (circular, coplanar approximation — a planning aid, not a guarantee;
    /// the real trajectory comes from <see cref="TrajectoryPredictor"/>).
    /// </summary>
    public readonly struct TransferPlan
    {
        public readonly double DepartureDvMps;       // from origin's orbital radius (heliocentric leg)
        public readonly double ArrivalDvMps;
        public readonly double TransferTimeSeconds;
        public readonly double RequiredPhaseAngleRad; // target lead angle at departure
        public readonly double NextWindowGameTime;
        public readonly double SynodicPeriodSeconds;
        public readonly double PlaneChangeDvMps;      // worst-case at transfer speed

        public TransferPlan(double dv1, double dv2, double time, double phase,
                            double window, double synodic, double planeDv)
        {
            DepartureDvMps = dv1; ArrivalDvMps = dv2; TransferTimeSeconds = time;
            RequiredPhaseAngleRad = phase; NextWindowGameTime = window;
            SynodicPeriodSeconds = synodic; PlaneChangeDvMps = planeDv;
        }
    }

    public static class TransferPlanner
    {
        /// <summary>Both bodies must share <paramref name="commonParent"/>.</summary>
        public static TransferPlan Plan(
            CelestialBodyId origin, CelestialBodyId target,
            CelestialBodyId commonParent, BodyRegistry registry, double fromGameTime)
        {
            var parentMu = registry.Get(commonParent).GravParameterMu;
            var oOrbit = registry.Get(origin).OrbitAroundParent
                         ?? throw new ArgumentException($"{origin} has no orbit");
            var tOrbit = registry.Get(target).OrbitAroundParent
                         ?? throw new ArgumentException($"{target} has no orbit");
            if (oOrbit.ParentBody != commonParent || tOrbit.ParentBody != commonParent)
                throw new ArgumentException("origin and target must orbit the common parent");

            double r1 = oOrbit.SemiMajorAxis, r2 = tOrbit.SemiMajorAxis;
            double aT = (r1 + r2) / 2.0;

            double v1 = Math.Sqrt(parentMu / r1);
            double v2 = Math.Sqrt(parentMu / r2);
            double vT1 = Math.Sqrt(parentMu * (2.0 / r1 - 1.0 / aT));
            double vT2 = Math.Sqrt(parentMu * (2.0 / r2 - 1.0 / aT));

            double dv1 = Math.Abs(vT1 - v1);
            double dv2 = Math.Abs(v2 - vT2);
            double tTransfer = Math.PI * Math.Sqrt(aT * aT * aT / parentMu);

            // Phase angle: target must lead (or lag, if inward) by π - n_target * t.
            double nT = Math.Sqrt(parentMu / (r2 * r2 * r2));
            double nO = Math.Sqrt(parentMu / (r1 * r1 * r1));
            double phase = WrapPi(Math.PI - nT * tTransfer);

            // Current phase from mean longitudes (circular approx).
            double lo = MeanLongitude(oOrbit, nO, fromGameTime);
            double lt = MeanLongitude(tOrbit, nT, fromGameTime);
            double current = WrapPi(lt - lo);

            double relRate = nT - nO;                       // <0 when target is outward
            double wait = WrapPositive(phase - current, relRate);
            double synodic = Math.Abs(2.0 * Math.PI / relRate);

            // Plane change at transfer speed (worst case, planning aid).
            double relInc = Math.Abs(tOrbit.Inclination - oOrbit.Inclination);
            double planeDv = 2.0 * vT2 * Math.Sin(relInc / 2.0);

            return new TransferPlan(dv1, dv2, tTransfer, phase,
                                    fromGameTime + wait, synodic, planeDv);
        }

        private static double MeanLongitude(Orbit o, double n, double t) =>
            Wrap2Pi(o.LongitudeOfAscendingNode + o.ArgumentOfPeriapsis
                    + o.MeanAnomalyAtEpoch + n * (t - o.EpochGameTime));

        private static double Wrap2Pi(double x) { x %= 2*Math.PI; return x < 0 ? x + 2*Math.PI : x; }
        private static double WrapPi(double x) { x = (x + Math.PI) % (2*Math.PI); return (x < 0 ? x + 2*Math.PI : x) - Math.PI; }

        /// <summary>Time until the phase deficit closes at the (signed) relative rate.</summary>
        private static double WrapPositive(double deficit, double rate)
        {
            double period = 2.0 * Math.PI / Math.Abs(rate);
            double t = deficit / rate;
            while (t < 0) t += period;
            return t % period;
        }
    }

    /// <summary>The burn to leave a parking orbit onto a departure hyperbola (NAV-9).</summary>
    public readonly struct EjectionBurn
    {
        /// <summary>Δv applied prograde at the parking orbit's periapsis (m/s).</summary>
        public readonly double DvMps;
        /// <summary>Asymptote true anomaly ν∞ = acos(−1/e) — the ejection angle from periapsis (rad).</summary>
        public readonly double EjectionAngleRad;
        /// <summary>Eccentricity of the ejection hyperbola (≥ 1; = 1 at v∞ = 0).</summary>
        public readonly double HyperbolaEccentricity;

        public EjectionBurn(double dvMps, double ejectionAngleRad, double hyperbolaEccentricity)
        {
            DvMps = dvMps; EjectionAngleRad = ejectionAngleRad; HyperbolaEccentricity = hyperbolaEccentricity;
        }
    }

    /// <summary>
    /// Ejection-burn planner (NAV-9): the heliocentric departure Δv from a
    /// <see cref="TransferPlan"/> is the hyperbolic excess speed v∞ the vessel
    /// needs relative to its parking body — not the burn itself. From a parking
    /// orbit you inject onto a departure hyperbola at periapsis (Oberth-optimal),
    /// so the real burn is v_ej − v_peri with v_ej = √(v∞² + 2μ/r_p). Pure math;
    /// the post-burn hyperbola isn't propagated (SimCore is elliptic-only).
    /// </summary>
    public static class EjectionPlanner
    {
        public static EjectionBurn FromParkingOrbit(Orbit parking, double vInfMps, BodyRegistry registry)
        {
            double mu = registry.Get(parking.ParentBody).GravParameterMu;
            double rp = parking.SemiMajorAxis * (1.0 - parking.Eccentricity);   // periapsis radius
            double vPeri = Math.Sqrt(mu * (2.0 / rp - 1.0 / parking.SemiMajorAxis));
            double vEj = Math.Sqrt(vInfMps * vInfMps + 2.0 * mu / rp);           // vis-viva on the hyperbola
            double e = 1.0 + rp * vInfMps * vInfMps / mu;
            double nuInf = Math.Acos(-1.0 / e);
            return new EjectionBurn(vEj - vPeri, nuInf, e);
        }
    }
}
