#nullable enable annotations

using System.Collections.Generic;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Link reachability (M4-T02, COMMS-1): direct line-of-sight links, body
    /// occlusion when a node passes behind the planet, and relay routing that
    /// restores the link. One planet of radius R at the origin.
    /// </summary>
    public sealed class CommLinkTests
    {
        private const double R = 6e5;

        private static BodyRegistry OnePlanet()
        {
            // parent = Root, no orbit -> the body sits at the world origin.
            var p = new CelestialBody(CelestialBodyId.Planet, "P", 1e14, 1e12, CelestialBodyId.Root, null, radius: R);
            return new BodyRegistry(new[] { p });
        }

        private static AntennaSpec Ant(bool relay) => new(1e12, 1.0, relay);

        private static CommNode Ground(Vector3d pos) =>
            new("gs:home", CommNodeKind.GroundStation, pos, Ant(true), null);

        private static CommNode Vessel(string id, Vector3d pos, bool relay) =>
            new(id, relay ? CommNodeKind.RelayVessel : CommNodeKind.EndpointVessel, pos, Ant(relay), VesselId.New());

        private static CommNetGraph Graph(params CommNode[] nodes)
        {
            var d = new Dictionary<string, CommNode>();
            foreach (var n in nodes) d[n.Id] = n;
            return new CommNetGraph(d);
        }

        [Test]
        public void DirectLineOfSight_IsLinked()
        {
            var bodies = OnePlanet();
            var graph = Graph(Ground(new Vector3d(R, 0, 0)), Vessel("v:A", new Vector3d(3 * R, 0, 0), false));

            var res = LinkEvaluator.Evaluate(graph, "v:A", bodies, 0.0);

            Assert.IsTrue(res.Linked);
            Assert.AreEqual("gs:home", res.Path[res.Path.Count - 1]);
        }

        [Test]
        public void BehindBody_NoRelay_IsNotLinked()
        {
            var bodies = OnePlanet();
            // v:B on the far side; the straight segment to the ground passes
            // through the planet -> occluded, and there is no relay to route via.
            var graph = Graph(Ground(new Vector3d(R, 0, 0)), Vessel("v:B", new Vector3d(-3 * R, 0, 0), false));

            var res = LinkEvaluator.Evaluate(graph, "v:B", bodies, 0.0);

            Assert.IsFalse(res.Linked);
        }

        [Test]
        public void RelayWithClearLineOfSight_RestoresLink()
        {
            var bodies = OnePlanet();
            var graph = Graph(
                Ground(new Vector3d(R, 0, 0)),
                Vessel("v:B", new Vector3d(-3 * R, 0, 0), false),
                Vessel("relay:1", new Vector3d(R, 6 * R, 0), relay: true));

            var res = LinkEvaluator.Evaluate(graph, "v:B", bodies, 0.0);

            Assert.IsTrue(res.Linked, "a relay with clear LoS to both ends restores the link");
            CollectionAssert.Contains((System.Collections.ICollection)res.Path, "relay:1");
            Assert.Greater(res.Margin, 0.0);
        }
    }
}
