#nullable enable annotations

using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// The blackout gate (M4-T04, COMMS-2/3): a networked capability (maneuver-
    /// node compute) is refused in blackout and allowed when linked, while the
    /// seated crew's direct hand-flight (throttle) is never gated.
    /// </summary>
    public sealed class BlackoutGateTests
    {
        private static ServerSimulation NewSim()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            return new ServerSimulation(world);
        }

        [Test]
        public void GateReflectsLinkStatus()
        {
            var sim = NewSim();
            var v = WorldSeed.SeedVesselId;
            sim.Links.Observe(v, false, 0.0);
            Assert.IsFalse(sim.Blackout.IsAvailable(v, NetworkedCapability.NodeCompute));
            sim.Links.Forget(v);
            sim.Links.Observe(v, true, 0.0);
            Assert.IsTrue(sim.Blackout.IsAvailable(v, NetworkedCapability.NodeCompute));
        }

        [Test]
        public void Blackout_RefusesNodeCompute_ButKeepsHandFlight()
        {
            var sim = NewSim();
            var v = WorldSeed.SeedVesselId;
            var nav = PlayerId.New();
            var pilot = PlayerId.New();
            sim.OccupyStation(nav, v, Station.Navigator);
            sim.OccupyStation(pilot, v, Station.Pilot);

            sim.Links.Observe(v, false, 0.0); // blackout

            // Networked capability (node compute) is cut...
            Assert.IsFalse(sim.SubmitManeuverNode(nav, v, new ManeuverNode(500.0, progradeMps: 50.0)));
            Assert.IsNull(sim.World.Vessels[v].ManeuverNode);

            // ...but the seated pilot still hand-flies (COMMS-3, Art. 5).
            Assert.IsTrue(sim.SubmitStationInput(pilot, v, ControllableSystem.Throttle, 0.5));
            Assert.AreEqual(0.5, sim.World.Vessels[v].ThrottleCommand, 1e-9);
        }

        [Test]
        public void RestoringLink_ReenablesNodeCompute()
        {
            var sim = NewSim();
            var v = WorldSeed.SeedVesselId;
            var nav = PlayerId.New();
            sim.OccupyStation(nav, v, Station.Navigator);

            sim.Links.Observe(v, true, 0.0); // linked
            Assert.IsTrue(sim.SubmitManeuverNode(nav, v, new ManeuverNode(500.0, progradeMps: 50.0)));
            Assert.IsTrue(sim.World.Vessels[v].ManeuverNode.HasValue);
        }
    }
}
