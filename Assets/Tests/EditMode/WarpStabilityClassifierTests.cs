using NUnit.Framework;
using System;
using KSPClone.SimCore;

namespace KSPClone.SimCore.Tests
{
    [TestFixture]
    public sealed class WarpStabilityClassifierTests
    {
        private static (BodyRegistry bodies, CelestialBody earth, Vector3d earthPos, Vector3d earthVel) Setup()
        {
            var bodies = WorldSeed.CreateBodies();
            Assert.IsTrue(bodies.TryGet(CelestialBodyId.Planet, out var earth));
            var earthPos = bodies.WorldPositionOf(CelestialBodyId.Planet, 0.0);
            Vector3d earthVel = Vector3d.Zero;
            if (earth.OrbitAroundParent is Orbit eo)
            {
                var (_, _, _, wv) = KeplerPropagator.WorldFrameStateAt(eo, 0.0, bodies);
                earthVel = wv;
            }
            return (bodies, earth, earthPos, earthVel);
        }

        private static Vessel Active(Vector3d worldPos, Vector3d worldVel, bool thrust = false) =>
            new(VesselId.New(), new Orbit(7_000_000.0, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Planet))
            {
                State = VesselState.ActivePhysics,
                CachedWorldPosition = worldPos,
                CachedWorldVelocity = worldVel,
                ThrustActive = thrust
            };

        [Test]
        public void StableCircularOrbit_IsStable_NotLanded()
        {
            var (bodies, earth, earthPos, earthVel) = Setup();
            double r = earth.Radius + 300_000.0;                 // 300 km altitude
            double vCirc = Math.Sqrt(earth.GravParameterMu / r);
            var v = Active(earthPos + new Vector3d(r, 0, 0), earthVel + new Vector3d(0, vCirc, 0));

            var verdict = new WarpStabilityClassifier().Classify(v, bodies, 0.0, underAtmosphere: false, out bool landed);

            Assert.AreEqual(WarpStability.Stable, verdict);
            Assert.IsFalse(landed);
        }

        [Test]
        public void RestingOnSurface_IsStable_AndLanded()
        {
            var (bodies, earth, earthPos, earthVel) = Setup();
            var v = Active(earthPos + new Vector3d(earth.Radius + 50.0, 0, 0), earthVel); // relVel ~ 0

            var verdict = new WarpStabilityClassifier().Classify(v, bodies, 0.0, underAtmosphere: false, out bool landed);

            Assert.AreEqual(WarpStability.Stable, verdict);
            Assert.IsTrue(landed);
        }

        [Test]
        public void ThrustingVessel_IsThrusting()
        {
            var (bodies, earth, earthPos, earthVel) = Setup();
            double r = earth.Radius + 300_000.0;
            double vCirc = Math.Sqrt(earth.GravParameterMu / r);
            var v = Active(earthPos + new Vector3d(r, 0, 0), earthVel + new Vector3d(0, vCirc, 0), thrust: true);

            Assert.AreEqual(WarpStability.Thrusting,
                new WarpStabilityClassifier().Classify(v, bodies, 0.0, underAtmosphere: false, out _));
        }

        [Test]
        public void InAtmosphere_IsInAtmosphere()
        {
            var (bodies, earth, earthPos, earthVel) = Setup();
            double r = earth.Radius + 300_000.0;
            double vCirc = Math.Sqrt(earth.GravParameterMu / r);
            var v = Active(earthPos + new Vector3d(r, 0, 0), earthVel + new Vector3d(0, vCirc, 0));

            Assert.AreEqual(WarpStability.InAtmosphere,
                new WarpStabilityClassifier().Classify(v, bodies, 0.0, underAtmosphere: true, out _));
        }

        [Test]
        public void SuborbitalLob_IsUnstable()
        {
            var (bodies, earth, earthPos, earthVel) = Setup();
            double r = earth.Radius + 100_000.0;                 // 100 km up...
            double vCirc = Math.Sqrt(earth.GravParameterMu / r);
            // ...but far too slow to orbit: an ellipse whose periapsis is well
            // below the surface (a ballistic lob), not warp-stable.
            var v = Active(earthPos + new Vector3d(r, 0, 0), earthVel + new Vector3d(0, vCirc * 0.4, 0));

            Assert.AreEqual(WarpStability.Unstable,
                new WarpStabilityClassifier().Classify(v, bodies, 0.0, underAtmosphere: false, out _));
        }
    }
}
