using System.Collections.Generic;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Net;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// P-1 wire-format round-trips. Full snapshots, raw doubles → encode/decode
    /// must be lossless (the reconciliation path in M1 depends on it).
    /// </summary>
    public sealed class WireCodecTests
    {
        [Test]
        public void Handshake_RoundTrips_AllVesselElements()
        {
            var id = VesselId.New();
            var orbit = new Orbit(7_000_000.5, 0.3, 0.5, 1.0, 2.0, 0.7, 123.0, CelestialBodyId.Planet);
            var msg = new WorldHandshakeMessage(456.0,
                new List<HandshakeVessel> { new(id, orbit, onRails: true) });

            var bytes = WireCodec.EncodeHandshake(msg);
            Assert.AreEqual(MessageType.Handshake, WireCodec.PeekType(bytes));

            var back = WireCodec.DecodeHandshake(bytes);
            Assert.AreEqual(456.0, back.GameTimeSeconds);
            Assert.AreEqual(1, back.Vessels.Count);
            var v = back.Vessels[0];
            Assert.AreEqual(id.Value, v.Id.Value);
            Assert.IsTrue(v.OnRails);
            Assert.AreEqual(CelestialBodyId.Planet, v.Orbit.ParentBody);
            Assert.AreEqual(orbit.SemiMajorAxis, v.Orbit.SemiMajorAxis);
            Assert.AreEqual(orbit.Eccentricity, v.Orbit.Eccentricity);
            Assert.AreEqual(orbit.Inclination, v.Orbit.Inclination);
            Assert.AreEqual(orbit.LongitudeOfAscendingNode, v.Orbit.LongitudeOfAscendingNode);
            Assert.AreEqual(orbit.ArgumentOfPeriapsis, v.Orbit.ArgumentOfPeriapsis);
            Assert.AreEqual(orbit.MeanAnomalyAtEpoch, v.Orbit.MeanAnomalyAtEpoch);
            Assert.AreEqual(orbit.EpochGameTime, v.Orbit.EpochGameTime);
        }

        [Test]
        public void Snapshot_RoundTrips_PositionVelocitySeq()
        {
            var id = VesselId.New();
            var pos = new Vector3d(1_234.5, -6_789.0, 42.0);
            var vel = new Vector3d(-1.5, 2.5, -3.5);
            var bundle = new SnapshotBundle(789.0, 42L,
                new List<VesselSnapshot> { new(id, 789.0, 42L, pos, vel) }, rate: 1000.0);

            var bytes = WireCodec.EncodeSnapshot(bundle);
            Assert.AreEqual(MessageType.Snapshot, WireCodec.PeekType(bytes));

            var back = WireCodec.DecodeSnapshot(bytes);
            Assert.AreEqual(789.0, back.GameTime);
            Assert.AreEqual(42L, back.Seq);
            Assert.AreEqual(1000.0, back.Rate); // warp rate replicated (WH-T01)
            Assert.AreEqual(1, back.Vessels.Count);
            var s = back.Vessels[0];
            Assert.AreEqual(id.Value, s.VesselId.Value);
            Assert.AreEqual(42L, s.Seq);
            Assert.AreEqual(pos.X, s.Position.X);
            Assert.AreEqual(pos.Y, s.Position.Y);
            Assert.AreEqual(pos.Z, s.Position.Z);
            Assert.AreEqual(vel.X, s.Velocity.X);
            Assert.AreEqual(vel.Y, s.Velocity.Y);
            Assert.AreEqual(vel.Z, s.Velocity.Z);
        }

        [Test]
        public void Snapshot_RoundTrips_AngularVelocityAndAck()
        {
            var id = VesselId.New();
            var angVel = new Vector3d(0.1, -0.2, 0.3);
            var bundle = new SnapshotBundle(1.0, 7L, new List<VesselSnapshot>
            {
                new(id, 1.0, 7L, Vector3d.Zero, Vector3d.Zero, angVel, lastProcessedClientTick: 99L),
            });

            var back = WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(bundle));
            var s = back.Vessels[0];
            Assert.AreEqual(angVel.X, s.AngularVelocity.X);
            Assert.AreEqual(angVel.Y, s.AngularVelocity.Y);
            Assert.AreEqual(angVel.Z, s.AngularVelocity.Z);
            Assert.AreEqual(99L, s.LastProcessedClientTick, "The reconciliation ack must survive the wire.");
        }

        [Test]
        public void Snapshot_RoundTrips_Orientation()
        {
            var id = VesselId.New();
            var orient = Quaterniond.FromAngularVelocity(new Vector3d(0.3, -0.4, 0.2), 1.1);
            var bundle = new SnapshotBundle(1.0, 7L, new List<VesselSnapshot>
            {
                new(id, 1.0, 7L, Vector3d.Zero, Vector3d.Zero, Vector3d.Zero, orient, 0L),
            });

            var back = WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(bundle));
            var s = back.Vessels[0];
            Assert.AreEqual(orient.X, s.Orientation.X, 1e-12);
            Assert.AreEqual(orient.Y, s.Orientation.Y, 1e-12);
            Assert.AreEqual(orient.Z, s.Orientation.Z, 1e-12);
            Assert.AreEqual(orient.W, s.Orientation.W, 1e-12, "Orientation must survive the wire (ADR-0019).");
        }

        [Test]
        public void Snapshot_RoundTrips_ManeuverNode_PresentAndCleared()
        {
            var id = VesselId.New();
            var node = new ManeuverNode(1234.5, progradeMps: 120.0, normalMps: -5.0, radialOutMps: 3.0);
            var withNode = new SnapshotBundle(1.0, 7L, new List<VesselSnapshot>
            {
                new(id, 1.0, 7L, Vector3d.Zero, Vector3d.Zero, Vector3d.Zero, Quaterniond.Identity, 0L, node),
            });

            var back = WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(withNode)).Vessels[0];
            Assert.IsTrue(back.ManeuverNode.HasValue);
            Assert.AreEqual(1234.5, back.ManeuverNode!.Value.GameTime);
            Assert.AreEqual(120.0, back.ManeuverNode.Value.ProgradeMps);
            Assert.AreEqual(-5.0, back.ManeuverNode.Value.NormalMps);
            Assert.AreEqual(3.0, back.ManeuverNode.Value.RadialOutMps);

            // A vessel with no node round-trips as null (has-node flag = false).
            var noNode = new SnapshotBundle(1.0, 8L, new List<VesselSnapshot> { new(id, 1.0, 8L, Vector3d.Zero, Vector3d.Zero) });
            Assert.IsNull(WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(noNode)).Vessels[0].ManeuverNode);
        }

        [Test]
        public void Snapshot_RoundTrips_Propulsion_PresentAndCleared()
        {
            var id = VesselId.New();
            var prop = new VesselPropulsion(propellantKg: 2500.0, massKg: 4500.0, ispSeconds: 300.0, capacityKg: 3000.0, thrustNewtons: 60000.0);
            var withProp = new SnapshotBundle(1.0, 7L, new List<VesselSnapshot>
            {
                new(id, 1.0, 7L, Vector3d.Zero, Vector3d.Zero, Vector3d.Zero, Quaterniond.Identity, 0L, null, prop),
            });

            var back = WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(withProp)).Vessels[0];
            Assert.IsTrue(back.Propulsion.HasValue);
            Assert.AreEqual(2500.0, back.Propulsion!.Value.PropellantKg);
            Assert.AreEqual(4500.0, back.Propulsion.Value.MassKg);
            Assert.AreEqual(300.0, back.Propulsion.Value.IspSeconds);
            Assert.AreEqual(3000.0, back.Propulsion.Value.CapacityKg);
            Assert.AreEqual(60000.0, back.Propulsion.Value.ThrustNewtons);

            var noProp = new SnapshotBundle(1.0, 8L, new List<VesselSnapshot> { new(id, 1.0, 8L, Vector3d.Zero, Vector3d.Zero) });
            Assert.IsNull(WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(noProp)).Vessels[0].Propulsion);
        }

        [Test]
        public void SetManeuverNode_RoundTrips_ChainAndCleared()
        {
            var id = VesselId.New();
            var set = WireCodec.EncodeSetManeuverNode(new SetManeuverNodeMessage(id, new[]
            {
                new ManeuverNode(500.0, progradeMps: 80.0),
                new ManeuverNode(5000.0, progradeMps: 40.0, normalMps: 10.0),
            }));
            Assert.AreEqual(MessageType.SetManeuverNode, WireCodec.PeekType(set));
            var back = WireCodec.DecodeSetManeuverNode(set);
            Assert.AreEqual(id.Value, back.VesselId.Value);
            Assert.AreEqual(2, back.Nodes.Count);
            Assert.AreEqual(500.0, back.Nodes[0].GameTime);
            Assert.AreEqual(80.0, back.Nodes[0].ProgradeMps);
            Assert.AreEqual(10.0, back.Nodes[1].NormalMps);

            var clear = WireCodec.DecodeSetManeuverNode(
                WireCodec.EncodeSetManeuverNode(new SetManeuverNodeMessage(id, (ManeuverNode?)null)));
            Assert.AreEqual(0, clear.Nodes.Count);
        }

        [Test]
        public void Snapshot_RoundTrips_ManeuverPlan()
        {
            var id = VesselId.New();
            var plans = new System.Collections.Generic.Dictionary<VesselId, System.Collections.Generic.IReadOnlyList<ManeuverNode>>
            {
                { id, new[] { new ManeuverNode(100.0, progradeMps: 5.0), new ManeuverNode(900.0, progradeMps: 0.0, radialOutMps: 2.0) } },
            };
            var bundle = new SnapshotBundle(1.0, 3L,
                new List<VesselSnapshot> { new(id, 1.0, 3L, Vector3d.Zero, Vector3d.Zero) },
                plans: plans);

            var back = WireCodec.DecodeSnapshot(WireCodec.EncodeSnapshot(bundle));
            Assert.IsTrue(back.Plans.TryGetValue(id, out var chain));
            Assert.AreEqual(2, chain.Count);
            Assert.AreEqual(900.0, chain[1].GameTime);
            Assert.AreEqual(2.0, chain[1].RadialOutMps);
        }

        [Test]
        public void Voice_RoundTrips_SenderSeqPayload()
        {
            var id = VesselId.New();
            var payload = new byte[] { 1, 2, 3, 250, 0, 42 };
            var back = WireCodec.DecodeVoice(WireCodec.EncodeVoice(new VoiceMessage(id, 77L, payload)));
            Assert.AreEqual(MessageType.Voice, WireCodec.PeekType(WireCodec.EncodeVoice(new VoiceMessage(id, 77L, payload))));
            Assert.AreEqual(id.Value, back.SenderVesselId.Value);
            Assert.AreEqual(77L, back.Seq);
            Assert.AreEqual(payload, back.Payload);
        }

        [Test]
        public void ClientCommand_RoundTrips_RequestAndApprove()
        {
            var req = WireCodec.EncodeClientCommand(ClientCommand.RequestWarp(1000.0, WarpKind.OnRails));
            Assert.AreEqual(MessageType.ClientCommand, WireCodec.PeekType(req));
            var rb = WireCodec.DecodeClientCommand(req);
            Assert.AreEqual(ClientCommandType.RequestWarp, rb.Type);
            Assert.AreEqual(1000.0, rb.Multiplier);
            Assert.AreEqual(WarpKind.OnRails, rb.Kind);

            var ab = WireCodec.DecodeClientCommand(
                WireCodec.EncodeClientCommand(ClientCommand.ApproveWarp()));
            Assert.AreEqual(ClientCommandType.ApproveWarp, ab.Type);
        }
    }
}
