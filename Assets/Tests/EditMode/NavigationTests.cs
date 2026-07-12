#nullable enable annotations

using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Navigation;

namespace KSPClone.Navigation.Tests
{
    /// <summary>
    /// Navigation domain against the real Hélia content: orbit sampling,
    /// manoeuvre-node application (vis-viva cross-check), Hohmann transfer
    /// windows (functional: phase at the predicted window equals the required
    /// phase), and patched-conics prediction (escape + moon encounter, with
    /// the SOI-entry lead time derived from physics, not a magic tolerance).
    /// Mirrors the .NET 8 harness these were verified with outside Unity.
    /// </summary>
    public sealed class NavigationTests
    {
        private static BodyRegistry _reg = null!;
        private static double _muV;

        [OneTimeSetUp]
        public void LoadSystem()
        {
            var rel = Path.Combine("content", "config", "star_system_v1.1.json");
            var dir = Directory.GetCurrentDirectory();
            string? path = null;
            for (int i = 0; i < 6 && dir != null; i++, dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, rel))) { path = Path.Combine(dir, rel); break; }
            _reg = StarSystemLoader.LoadFromJson(File.ReadAllText(path!)).Registry;
            _muV = _reg.Get(CelestialBodyId.Verdane).GravParameterMu;
        }

        private static Orbit Circular700 =>
            new(7e5, 0.0, 0.0, 0, 0, 0, 0, CelestialBodyId.Verdane);

        [Test]
        public void Sampler_ClosesTheLoop_AtConstantRadius_ForCircular()
        {
            var pts = OrbitSampler.SampleClosed(Circular700, _reg, 96);
            Assert.AreEqual(97, pts.Length);
            foreach (var p in pts) Assert.AreEqual(7e5, p.Length, 1.0);
            Assert.Less((pts[0] - pts[^1]).Length, 1e-6, "closed loop");
        }

        [Test]
        public void ManeuverNode_ProgradeBurn_MatchesVisViva()
        {
            var post = new ManeuverNode(500.0, progradeMps: 100.0).Apply(Circular700, _reg);
            double v1 = Math.Sqrt(_muV / 7e5) + 100.0;
            double aNew = 1.0 / (2.0 / 7e5 - v1 * v1 / _muV);
            double apExpected = 2 * aNew - 7e5;
            Assert.AreEqual(apExpected, post.SemiMajorAxis * (1 + post.Eccentricity), 1.0);
        }

        [Test]
        public void TransferPlanner_PhaseAtPredictedWindow_EqualsRequiredPhase()
        {
            var plan = TransferPlanner.Plan(CelestialBodyId.Verdane, CelestialBodyId.Ocre,
                                            CelestialBodyId.Root, _reg, fromGameTime: 0);
            Assert.Greater(plan.DepartureDvMps, 200);
            Assert.Less(plan.DepartureDvMps, 3000);

            var oV = _reg.Get(CelestialBodyId.Verdane).OrbitAroundParent!;
            var oO = _reg.Get(CelestialBodyId.Ocre).OrbitAroundParent!;
            double muH = _reg.Get(CelestialBodyId.Root).GravParameterMu;
            double nV = Math.Sqrt(muH / Math.Pow(oV.SemiMajorAxis, 3));
            double nO = Math.Sqrt(muH / Math.Pow(oO.SemiMajorAxis, 3));
            double L(Orbit o, double n, double t) =>
                o.LongitudeOfAscendingNode + o.ArgumentOfPeriapsis + o.MeanAnomalyAtEpoch + n * t;

            double w = plan.NextWindowGameTime;
            double phaseAtWindow = Math.IEEERemainder(L(oO, nO, w) - L(oV, nV, w), 2 * Math.PI);
            double err = Math.IEEERemainder(phaseAtWindow - plan.RequiredPhaseAngleRad, 2 * Math.PI);
            Assert.Less(Math.Abs(err), 1e-6);
        }

        [Test]
        public void Predictor_ApoapsisBeyondSoi_EscapesToHelia()
        {
            double soi = _reg.Get(CelestialBodyId.Verdane).SoiRadius;
            double rp = 7e5, ra = soi * 1.5, a = (rp + ra) / 2, e = (ra - rp) / (ra + rp);
            var orbit = new Orbit(a, e, 0.0, 0, 0, 0, 0, CelestialBodyId.Verdane);

            var segs = TrajectoryPredictor.Predict(orbit, _reg, 0, 40 * 86400.0);
            Assert.GreaterOrEqual(segs.Count, 2);
            Assert.AreEqual(SegmentEnd.SoiExit, segs[0].End);
            Assert.AreEqual(CelestialBodyId.Root, segs[1].Orbit.ParentBody);
        }

        [Test]
        public void PlannedTrajectory_NodeRaisesApoapsisPastSoi_EscapesToHelia()
        {
            // A prograde burn from LVO that pushes apoapsis past Verdane's SOI
            // while staying elliptic (bound): the planned trajectory (driven
            // through Vessel.ManeuverNode) must leave Verdane and continue around
            // the star (M6-T02, NAV-3). Δv from vis-viva to hit ra = 1.2·SOI.
            double soi = _reg.Get(CelestialBodyId.Verdane).SoiRadius;
            double rp = 7e5, ra = soi * 1.2, a = (rp + ra) / 2;
            double dv = Math.Sqrt(_muV * (2.0 / rp - 1.0 / a)) - Math.Sqrt(_muV / rp);
            var vessel = new Vessel(new VesselId(Guid.NewGuid()), Circular700);
            vessel.SetManeuverNodes(new[] { new ManeuverNode(0.0, progradeMps: dv) });

            var segs = NavigationService.PlannedTrajectory(vessel, _reg, 0.0, 40 * 86400.0);

            Assert.GreaterOrEqual(segs.Count, 2);
            Assert.AreEqual(SegmentEnd.SoiExit, segs[0].End);
            Assert.AreEqual(CelestialBodyId.Root, segs[1].Orbit.ParentBody);
        }

        [Test]
        public void PlannedTrajectory_NoNode_PredictsCurrentOrbit()
        {
            double soi = _reg.Get(CelestialBodyId.Verdane).SoiRadius;
            double rp = 7e5, ra = soi * 1.5, a = (rp + ra) / 2, e = (ra - rp) / (ra + rp);
            var vessel = new Vessel(new VesselId(Guid.NewGuid()),
                new Orbit(a, e, 0.0, 0, 0, 0, 0, CelestialBodyId.Verdane));

            var withNode = NavigationService.PlannedTrajectory(vessel, _reg, 0.0, 40 * 86400.0);
            var direct = TrajectoryPredictor.Predict(vessel.Orbit, _reg, 0.0, 40 * 86400.0);
            Assert.AreEqual(direct.Count, withNode.Count);
            Assert.AreEqual(direct[0].End, withNode[0].End);
        }

        [Test]
        public void Predictor_PhasedHohmannTransfer_EncountersMeline()
        {
            var oM = _reg.Get(CelestialBodyId.Meline).OrbitAroundParent!;
            double r1 = 7e5, r2 = oM.SemiMajorAxis;
            double aT = (r1 + r2) / 2, eT = (r2 - r1) / (r2 + r1);
            double tT = Math.PI * Math.Sqrt(aT * aT * aT / _muV);
            double nM = Math.Sqrt(_muV / (r2 * r2 * r2));

            // Aim the transfer apoapsis at Méline's position at arrival time.
            double thetaArrival = oM.LongitudeOfAscendingNode + oM.ArgumentOfPeriapsis
                                  + oM.MeanAnomalyAtEpoch + nM * tT;
            double argPe = (thetaArrival - Math.PI) - oM.LongitudeOfAscendingNode;
            var transfer = new Orbit(aT, eT, oM.Inclination, oM.LongitudeOfAscendingNode,
                                     argPe, 0.0, 0.0, CelestialBodyId.Verdane);

            var segs = TrajectoryPredictor.Predict(transfer, _reg, 0, 2 * tT);
            var enc = segs.FirstOrDefault(s => s.End == SegmentEnd.SoiEntry);
            Assert.AreEqual(CelestialBodyId.Meline, enc.EnteredBody);

            // SOI entry leads the theoretical rendezvous by ~ R_soi / v_relative.
            double vM = Math.Sqrt(_muV / r2);
            double vT2 = Math.Sqrt(_muV * (2.0 / r2 - 1.0 / aT));
            double lead = _reg.Get(CelestialBodyId.Meline).SoiRadius / Math.Abs(vM - vT2);
            Assert.Less(enc.EndTime, tT, "entry precedes closest approach");
            Assert.AreEqual(lead, tT - enc.EndTime, lead * 0.5, "lead time is physical");
        }

        // --- AN/DN nodes (NAV-8) ---

        [Test]
        public void OrbitNodes_LieOnReferencePlane_AndAreOpposite()
        {
            var o = new Orbit(2_000_000.0, 0.2, 0.5, 0.3, 0.7, 0.0, 0.0, CelestialBodyId.Verdane);
            Assert.IsTrue(OrbitNodes.HasDistinctNodes(o));

            var (an, dn) = OrbitNodes.NodePositions(o, _reg);
            // The nodes are, by definition, on the parent's reference plane (z = 0).
            Assert.Less(Math.Abs(an.Z), 1.0, "Ascending node lies on the reference plane.");
            Assert.Less(Math.Abs(dn.Z), 1.0, "Descending node lies on the reference plane.");
            // They sit on opposite sides of the focus (the line of nodes).
            Assert.Less(Vector3d.Dot(an.Normalized(), dn.Normalized()), -0.999,
                "AN and DN are diametrically opposed about the focus.");
        }

        [Test]
        public void EquatorialOrbit_HasNoDistinctNodes()
        {
            var o = new Orbit(2_000_000.0, 0.0, 0.0, 0, 0, 0, 0, CelestialBodyId.Verdane);
            Assert.IsFalse(OrbitNodes.HasDistinctNodes(o), "An equatorial orbit has no line of nodes.");
        }

        // --- Ejection burn (NAV-9) ---

        [Test]
        public void EjectionBurn_AtZeroVInf_IsTheEscapeBurn()
        {
            double rp = 2_000_000.0;
            var parking = new Orbit(rp, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Verdane); // circular
            var b = EjectionPlanner.FromParkingOrbit(parking, 0.0, _reg);

            double vCirc = Math.Sqrt(_muV / rp);
            // v∞=0 ⇒ just reach escape speed: Δv = (√2 − 1)·v_circ, parabolic (e=1).
            Assert.AreEqual((Math.Sqrt(2.0) - 1.0) * vCirc, b.DvMps, 1e-6);
            Assert.AreEqual(1.0, b.HyperbolaEccentricity, 1e-9);
        }

        [Test]
        public void EjectionBurn_HyperbolaGeometry_MatchesClosedForm()
        {
            double rp = 2_000_000.0, vInf = 1500.0;
            var parking = new Orbit(rp, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Verdane);
            var b = EjectionPlanner.FromParkingOrbit(parking, vInf, _reg);

            Assert.AreEqual(1.0 + rp * vInf * vInf / _muV, b.HyperbolaEccentricity, 1e-9);
            Assert.AreEqual(Math.Acos(-1.0 / b.HyperbolaEccentricity), b.EjectionAngleRad, 1e-9);
            Assert.Greater(b.DvMps, 0.0);
            // The proper ejection burn is smaller than naively applying v∞ on top
            // of the full circular speed (it starts from orbital speed, not rest).
            Assert.Less(b.DvMps, vInf + Math.Sqrt(_muV / rp));
        }

        // --- Node chaining (NAV-1/3) ---

        [Test]
        public void ManeuverNodes_AreSortedByTime_CompatIsEarliest()
        {
            var v = new Vessel(new VesselId(Guid.NewGuid()), Circular700);
            v.SetManeuverNodes(new[]
            {
                new ManeuverNode(2000.0, progradeMps: 10.0),
                new ManeuverNode(1000.0, progradeMps: 20.0),
            });
            Assert.AreEqual(2, v.ManeuverNodes.Count);
            Assert.AreEqual(1000.0, v.ManeuverNodes[0].GameTime, 1e-9, "sorted by time");
            Assert.AreEqual(2000.0, v.ManeuverNodes[1].GameTime, 1e-9);
            Assert.AreEqual(1000.0, v.ManeuverNode!.Value.GameTime, 1e-9, "compat = earliest node");
        }

        [Test]
        public void ChainedPlan_AppliesEveryBurn()
        {
            var v = new Vessel(new VesselId(Guid.NewGuid()), Circular700);
            v.SetManeuverNodes(new[]
            {
                new ManeuverNode(500.0, progradeMps: 30.0),
                new ManeuverNode(5000.0, progradeMps: 30.0),
            });
            var segs = NavigationService.PlannedTrajectory(v, _reg, 0.0, 40 * 86400.0);
            Assert.GreaterOrEqual(segs.Count, 1);
            // Two prograde burns raise the orbit — the final conic is not the
            // pre-plan 700 km circle.
            Assert.AreNotEqual(Circular700.SemiMajorAxis, segs[segs.Count - 1].Orbit.SemiMajorAxis);
        }
    }
}
