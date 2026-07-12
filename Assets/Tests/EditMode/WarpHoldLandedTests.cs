using NUnit.Framework;
using KSPClone.SimCore;

namespace KSPClone.SimCore.Tests
{
    [TestFixture]
    public sealed class WarpHoldLandedTests
    {
        // A landed, at-rest vessel must warp without sinking: held at a fixed
        // parent-relative offset (WH-T04), co-moving with its body, then restored
        // to that exact pose — never fitted to a sub-surface Kepler orbit.
        [Test]
        public void LandedHold_KeepsSurfaceAltitude_ThenRestoresAtRest()
        {
            var bodies = WorldSeed.CreateBodies();
            var world = new SimWorld(bodies);
            var registry = new BubbleRegistry();
            var promotion = new PromotionController(world, new BubbleManager(registry), registry);
            var demotion = new DemotionController(world, registry, new WarpSafeEvaluator());

            var earthPos0 = bodies.WorldPositionOf(CelestialBodyId.Planet, 0.0);
            var offset = new Vector3d(WorldSeed.EarthRadius + 50.0, 0, 0); // 50 m up, at rest
            var v = new Vessel(VesselId.New(),
                new Orbit(WorldSeed.EarthRadius + 50.0, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Planet))
            {
                State = VesselState.ActivePhysics,
                CachedWorldPosition = earthPos0 + offset,
                CachedWorldVelocity = Vector3d.Zero,
            };
            world.RegisterVessel(v);
            var bubble = registry.Create(earthPos0 + offset);
            bubble.Add(v.Id);
            v.BubbleId = bubble.Id;

            // Landed-hold: capture the fixed offset, go on-rails.
            Assert.IsTrue(demotion.ForceHoldLanded(v.Id));
            Assert.AreEqual(VesselState.OnRails, v.State);
            Assert.IsTrue(v.HeldSurfaceOffset.HasValue);
            Assert.AreEqual(offset.X, v.HeldSurfaceOffset!.Value.X, 1e-6);

            // Warp forward 20 h: the vessel co-moves with Earth and keeps the same
            // altitude — it must NOT sink (the sub-surface-Kepler failure mode).
            for (int i = 0; i < 20; i++) world.Tick(3600.0);
            double t = world.Clock.GameTimeSeconds;
            var earthPosT = bodies.WorldPositionOf(CelestialBodyId.Planet, t);
            double altitude = (v.CachedWorldPosition!.Value - earthPosT).Length - WorldSeed.EarthRadius;
            Assert.AreEqual(50.0, altitude, 1e-3, "Landed-held vessel keeps its surface altitude.");

            // Restore: promotion samples the held pose (not the surface orbit) and
            // clears the hold.
            promotion.RequestPlayerLoad(v.Id);
            promotion.RunPass(t);
            Assert.AreEqual(VesselState.ActivePhysics, v.State);
            Assert.IsFalse(v.HeldSurfaceOffset.HasValue, "Hold cleared on restore.");
            double altAfter = (v.CachedWorldPosition!.Value - earthPosT).Length - WorldSeed.EarthRadius;
            Assert.AreEqual(50.0, altAfter, 1e-3, "Restored at the held surface pose.");
            Assert.AreEqual(0.0, v.CachedWorldVelocity!.Value.Length, 1e-6, "Restored at rest.");
        }
    }
}
