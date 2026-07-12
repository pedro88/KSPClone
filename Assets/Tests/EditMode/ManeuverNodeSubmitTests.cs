#nullable enable annotations

using NUnit.Framework;
using KSPClone.SimCore;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Navigator-gated maneuver-node editing (M6-T01, NAV-1/2, CREW-1): only the
    /// seated Navigator may set/replace/clear the authoritative
    /// <see cref="Vessel.ManeuverNode"/>; anyone else is refused; a past-time
    /// node is rejected. Headless against ServerSimulation.
    /// </summary>
    public sealed class ManeuverNodeSubmitTests
    {
        private static ServerSimulation NewSim()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            return new ServerSimulation(world);
        }

        [Test]
        public void NavigatorOccupant_SetsNode_Authoritative()
        {
            var sim = NewSim();
            var nav = PlayerId.New();
            sim.OccupyStation(nav, WorldSeed.SeedVesselId, Station.Navigator);
            sim.Links.Observe(WorldSeed.SeedVesselId, true, 0.0); // node compute needs a link (COMMS-2)

            var node = new ManeuverNode(500.0, progradeMps: 120.0, normalMps: 10.0);
            Assert.IsTrue(sim.SubmitManeuverNode(nav, WorldSeed.SeedVesselId, node));

            var stored = sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode;
            Assert.IsTrue(stored.HasValue);
            Assert.AreEqual(500.0, stored!.Value.GameTime, 1e-9);
            Assert.AreEqual(120.0, stored.Value.ProgradeMps, 1e-9);
            Assert.AreEqual(10.0, stored.Value.NormalMps, 1e-9);
        }

        [Test]
        public void NonNavigator_Refused_NodeUnchanged()
        {
            var sim = NewSim();
            var pilot = PlayerId.New();
            sim.OccupyStation(pilot, WorldSeed.SeedVesselId, Station.Pilot);

            Assert.IsFalse(sim.SubmitManeuverNode(pilot, WorldSeed.SeedVesselId,
                new ManeuverNode(500.0, progradeMps: 50.0)));
            Assert.IsNull(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode);
            Assert.AreEqual(1, sim.RejectedStationInputs);
        }

        [Test]
        public void NullClearsNode()
        {
            var sim = NewSim();
            var nav = PlayerId.New();
            sim.OccupyStation(nav, WorldSeed.SeedVesselId, Station.Navigator);
            sim.Links.Observe(WorldSeed.SeedVesselId, true, 0.0); // node compute needs a link (COMMS-2)

            Assert.IsTrue(sim.SubmitManeuverNode(nav, WorldSeed.SeedVesselId,
                new ManeuverNode(500.0, progradeMps: 50.0)));
            Assert.IsTrue(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode.HasValue);

            Assert.IsTrue(sim.SubmitManeuverNode(nav, WorldSeed.SeedVesselId, null));
            Assert.IsNull(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode);
        }

        [Test]
        public void PastTimeNode_Refused()
        {
            var sim = NewSim();
            var nav = PlayerId.New();
            sim.OccupyStation(nav, WorldSeed.SeedVesselId, Station.Navigator);

            // Clock is at 0 in a freshly seeded world; a node in the past is invalid.
            Assert.IsFalse(sim.SubmitManeuverNode(nav, WorldSeed.SeedVesselId,
                new ManeuverNode(-10.0, progradeMps: 50.0)));
            Assert.IsNull(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode);
            Assert.AreEqual(1, sim.RejectedStationInputs);
        }
    }
}
