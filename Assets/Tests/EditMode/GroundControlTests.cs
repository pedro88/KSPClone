#nullable enable annotations

using System.Collections.Generic;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Ground control (M4-T09/T10/T12, COMMS-5/6): opt-in multi assignment,
    /// presence-based bonuses, a read-only projection, and no physics authority.
    /// </summary>
    public sealed class GroundControlTests
    {
        [Test]
        public void Assignment_OptIn_Multi_Optional_WithPresenceBonus()
        {
            var gc = new GroundControlAssignment();
            Assert.IsFalse(gc.AnyAssigned, "optional: unstaffed by default");
            Assert.AreEqual(GroundControlBonus.Baseline.AntennaMarginBonus, GroundControlBonus.For(gc).AntennaMarginBonus);

            var a = PlayerId.New();
            var b = PlayerId.New();
            Assert.IsTrue(gc.Claim(a));
            Assert.IsTrue(gc.Claim(b)); // multiple assignees
            Assert.AreEqual(2, gc.AssigneeCount);
            Assert.AreEqual(GroundControlBonus.Active.ScienceMultiplier, GroundControlBonus.For(gc).ScienceMultiplier);

            gc.Release(a);
            Assert.IsTrue(gc.AnyAssigned, "still one assignee -> bonus stays active");
            gc.Release(b);
            Assert.IsFalse(gc.AnyAssigned);
            Assert.AreEqual(GroundControlBonus.Baseline.ScienceMultiplier, GroundControlBonus.For(gc).ScienceMultiplier,
                "reverts to baseline when none assigned");
        }

        [Test]
        public void AntennaBonus_RestoresAMarginalLink()
        {
            const double R = 6e5;
            var bodies = new BodyRegistry(new[]
            {
                new CelestialBody(CelestialBodyId.Planet, "P", 1e14, 1e12, CelestialBodyId.Root, null, radius: R),
            });

            var ground = new CommNode("gs:home", CommNodeKind.GroundStation, new Vector3d(R, 0, 0),
                new AntennaSpec(1e6, 1.0, true), null);
            var vpos = new Vector3d(R + 1.05e6, 0, 0); // 1.05e6 from ground: just past baseline range

            CommNode Vessel(double power) => new("v:A", CommNodeKind.EndpointVessel, vpos,
                new AntennaSpec(1e6, power, false), VesselId.New());
            CommNetGraph Graph(CommNode v) =>
                new(new Dictionary<string, CommNode> { [ground.Id] = ground, [v.Id] = v });

            Assert.IsFalse(LinkEvaluator.Evaluate(Graph(Vessel(1.0)), "v:A", bodies, 0.0).Linked,
                "baseline: out of range");
            double boosted = 1.0 + GroundControlBonus.Active.AntennaMarginBonus; // 1.2
            Assert.IsTrue(LinkEvaluator.Evaluate(Graph(Vessel(boosted)), "v:A", bodies, 0.0).Linked,
                "ground-control antenna bonus closes the marginal link");
        }

        [Test]
        public void GroundControl_GrantsNoPhysicsAuthority()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            var sim = new ServerSimulation(world);
            var p = PlayerId.New();
            sim.GroundControl.Claim(p); // assigned, but occupies no station

            Assert.IsFalse(sim.SubmitStationInput(p, WorldSeed.SeedVesselId, ControllableSystem.Throttle, 0.5),
                "assignment is not physics authority");
            Assert.AreEqual(0.0, sim.World.Vessels[WorldSeed.SeedVesselId].ThrottleCommand, 1e-9);
        }

        [Test]
        public void ReadModel_ProjectsVesselsNodesAndBonus()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            var stations = new GroundStationRegistry();
            stations.Add("home", CelestialBodyId.Planet, new Vector3d(WorldSeed.EarthRadius, 0, 0), new AntennaSpec(1e9, 1, true));
            var graph = CommNetGraph.Assemble(stations, world.Vessels.Values, world.Bodies, 0.0,
                _ => new AntennaSpec(1e8, 1, false));
            var gc = new GroundControlAssignment();

            var m = GroundControlReadModel.Build(world, graph, gc);
            Assert.AreEqual(world.Vessels.Count, m.Vessels.Count);
            Assert.AreEqual(graph.Nodes.Count, m.CommNetNodes.Count);
            Assert.AreEqual(GroundControlBonus.Baseline.ScienceMultiplier, m.Bonus.ScienceMultiplier);

            gc.Claim(PlayerId.New());
            Assert.AreEqual(GroundControlBonus.Active.ScienceMultiplier,
                GroundControlReadModel.Build(world, graph, gc).Bonus.ScienceMultiplier);
        }
    }
}
