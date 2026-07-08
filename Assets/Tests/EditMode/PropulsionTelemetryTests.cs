#nullable enable annotations

using NUnit.Framework;
using KSPClone.SimCore;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Server stamps per-vessel propulsion telemetry (fuel/mass/Isp) each tick
    /// from the engine + mass registries, for the cockpit fuel/Δv HUD.
    /// </summary>
    public sealed class PropulsionTelemetryTests
    {
        [Test]
        public void StampsPropulsion_FromEngineAndMassRegistries()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            var sim = new ServerSimulation(world);
            sim.Masses.Set(WorldSeed.SeedVesselId, WorldSeed.CreateMass());     // 5000 kg
            sim.Engines.Set(WorldSeed.SeedVesselId, WorldSeed.CreateEngines()); // 3000 kg prop, Isp 300

            sim.Advance(SimScheduler.FixedDt);

            var p = world.Vessels[WorldSeed.SeedVesselId].Propulsion;
            Assert.IsTrue(p.HasValue);
            Assert.AreEqual(WorldSeed.SeedPropellantKg, p!.Value.PropellantKg, 1.0);
            Assert.AreEqual(WorldSeed.SeedWetMassKg, p.Value.MassKg, 1.0);
            Assert.AreEqual(WorldSeed.SeedEngineIspS, p.Value.IspSeconds, 1e-6);
            Assert.AreEqual(WorldSeed.SeedPropellantKg, p.Value.CapacityKg, 1e-6);
        }

        [Test]
        public void NoEngines_LeavesPropulsionNull()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            var sim = new ServerSimulation(world);

            sim.Advance(SimScheduler.FixedDt);

            Assert.IsNull(world.Vessels[WorldSeed.SeedVesselId].Propulsion);
        }
    }
}
