#nullable enable annotations

using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// CommNet graph assembly (M4-T01, COMMS-1): ground stations + antenna-
    /// bearing vessels become nodes at their world positions for a game-time.
    /// </summary>
    public sealed class CommNetGraphTests
    {
        private static AntennaSpec Ant(bool relay = false) => new(1e8, 1.0, relay);

        [Test]
        public void Assemble_TwoGroundStations_ThreeVessels_FiveNodesAtPropagatorPositions()
        {
            var bodies = WorldSeed.CreateBodies();
            const double t = 1234.0;

            var stations = new GroundStationRegistry();
            stations.Add("KSC", CelestialBodyId.Planet, new Vector3d(WorldSeed.EarthRadius, 0, 0), Ant());
            stations.Add("Poles", CelestialBodyId.Planet, new Vector3d(0, WorldSeed.EarthRadius, 0), Ant());

            var vessels = new[]
            {
                new Vessel(VesselId.New(), new Orbit(7e6, 0, 0, 0, 0, 0, 0, CelestialBodyId.Planet)),
                new Vessel(VesselId.New(), new Orbit(8e6, 0.1, 0, 0, 0, 1.0, 0, CelestialBodyId.Planet)),
                new Vessel(VesselId.New(), new Orbit(4.0e8, 0, 0, 0, 0, 0, 0, CelestialBodyId.Planet)),
            };

            var graph = CommNetGraph.Assemble(stations, vessels, bodies, t, _ => Ant());

            Assert.AreEqual(5, graph.Nodes.Count);
            Assert.AreEqual(2, graph.Nodes.Values.Count(n => n.Kind == CommNodeKind.GroundStation));
            Assert.AreEqual(3, graph.Nodes.Values.Count(n => n.VesselId.HasValue));

            // Ground node sits at body-world-position + its body-frame offset.
            var earth = bodies.WorldPositionOf(CelestialBodyId.Planet, t);
            var ksc = graph.Nodes["gs:KSC"];
            Assert.AreEqual((earth + new Vector3d(WorldSeed.EarthRadius, 0, 0)).Length, ksc.WorldPosition.Length, 1.0);

            // Vessel node sits at the closed-form on-rails world position.
            var v0 = vessels[0];
            var expected = CommNetGraph.VesselWorldPosition(v0, bodies, t);
            var node0 = graph.Nodes["v:" + v0.Id.Value];
            Assert.AreEqual(expected.X, node0.WorldPosition.X, 1e-6);
            Assert.AreEqual(expected.Y, node0.WorldPosition.Y, 1e-6);
        }

        [Test]
        public void Assemble_SkipsVesselsWithoutAntenna()
        {
            var bodies = WorldSeed.CreateBodies();
            var stations = new GroundStationRegistry();
            var vessels = new[] { new Vessel(VesselId.New(), new Orbit(7e6, 0, 0, 0, 0, 0, 0, CelestialBodyId.Planet)) };

            var graph = CommNetGraph.Assemble(stations, vessels, bodies, 0.0, _ => null);

            Assert.AreEqual(0, graph.Nodes.Count, "A vessel with no antenna contributes no node.");
        }
    }
}
