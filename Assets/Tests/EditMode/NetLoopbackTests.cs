using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Net;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// End-to-end server → wire → client over the in-process loopback transport:
    /// handshake on connect, snapshot stream, and a client warp command routed
    /// back to the authoritative sim. Exercises the full WireCodec path without
    /// sockets (the LiteNetLib transport is a drop-in for the same interfaces).
    /// </summary>
    public sealed class NetLoopbackTests
    {
        private static ServerSimulation NewSim()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            WorldSeed.Seed(world);
            return new ServerSimulation(world);
        }

        [Test]
        public void Connect_DeliversHandshake_ToClient()
        {
            var sim = NewSim();
            var lb = new LoopbackTransport();
            var host = new ServerNetHost(lb.Server, sim);
            var client = new ClientNetPeer(lb.Client);

            host.Poll();    // peer connects → handshake queued
            client.Poll();  // client drains → applies handshake

            Assert.AreEqual(1, sim.Connections.ConnectedCount);
            Assert.AreEqual(1, client.World.Vessels.Count);
            Assert.IsTrue(client.World.Vessels.ContainsKey(WorldSeed.SeedVesselId));
            Assert.AreEqual(0.0, client.ServerGameTime, 1e-9);
        }

        [Test]
        public void Snapshots_StreamToClient_AfterAdvance()
        {
            var sim = NewSim();
            var lb = new LoopbackTransport();
            var host = new ServerNetHost(lb.Server, sim);
            var client = new ClientNetPeer(lb.Client);

            host.Poll();
            client.Poll();

            for (int i = 0; i < 30; i++) sim.Advance(SimScheduler.FixedDt); // ~0.5 s → snapshots queued
            client.Poll();

            Assert.Greater(client.ServerGameTime, 0.0, "client clock advanced from snapshots");
            Assert.IsTrue(client.TrySampleVessel(WorldSeed.SeedVesselId, out var pos), "client received snapshots");
            Assert.Greater(pos.Length, 0.0);
        }

        [Test]
        public void NavigatorSetsManeuverNode_ReplicatesInSnapshot()
        {
            var sim = NewSim();
            var lb = new LoopbackTransport();
            var host = new ServerNetHost(lb.Server, sim);
            var client = new ClientNetPeer(lb.Client);

            host.Poll(); client.Poll();

            client.OccupyStation(WorldSeed.SeedVesselId, Station.Navigator);
            host.Poll();
            sim.Links.Observe(WorldSeed.SeedVesselId, true, 0.0); // node compute needs a link (COMMS-2)
            client.SetManeuverNode(WorldSeed.SeedVesselId, new ManeuverNode(1000.0, progradeMps: 90.0));
            host.Poll();

            // Server accepted it authoritatively (NAV-2).
            Assert.IsTrue(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode.HasValue);

            for (int i = 0; i < 30; i++) sim.Advance(SimScheduler.FixedDt);
            client.Poll();

            Assert.IsTrue(client.TryGetManeuverNode(WorldSeed.SeedVesselId, out var node),
                "the authoritative node replicates back in the snapshot (NAV-4)");
            Assert.AreEqual(1000.0, node.GameTime, 1e-9);
            Assert.AreEqual(90.0, node.ProgradeMps, 1e-9);
        }

        [Test]
        public void NonNavigatorNodeRequest_Refused_NoNodeReplicated()
        {
            var sim = NewSim();
            var lb = new LoopbackTransport();
            var host = new ServerNetHost(lb.Server, sim);
            var client = new ClientNetPeer(lb.Client);

            host.Poll(); client.Poll();

            client.OccupyStation(WorldSeed.SeedVesselId, Station.Pilot);
            host.Poll();
            client.SetManeuverNode(WorldSeed.SeedVesselId, new ManeuverNode(1000.0, progradeMps: 90.0));
            host.Poll();

            Assert.IsNull(sim.World.Vessels[WorldSeed.SeedVesselId].ManeuverNode);
            Assert.AreEqual(1, sim.RejectedStationInputs);

            for (int i = 0; i < 30; i++) sim.Advance(SimScheduler.FixedDt);
            client.Poll();

            Assert.IsFalse(client.TryGetManeuverNode(WorldSeed.SeedVesselId, out _),
                "a refused request never becomes authoritative state (NET-1)");
        }

        [Test]
        public void ClientWarpRequest_RoutesToServer_AndActivates()
        {
            var sim = NewSim();
            var lb = new LoopbackTransport();
            var host = new ServerNetHost(lb.Server, sim);
            var client = new ClientNetPeer(lb.Client);

            host.Poll();
            client.Poll();

            client.RequestWarp(1000.0, WarpKind.OnRails);
            host.Poll();   // server drains the command → applies

            Assert.AreEqual(WarpState.Active, sim.Warp.State);
            Assert.AreEqual(1000.0, sim.World.Clock.Rate);
        }
    }
}
