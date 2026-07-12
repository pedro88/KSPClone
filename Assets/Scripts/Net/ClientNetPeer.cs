using System;
using System.Collections.Generic;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.Net
{
    /// <summary>
    /// Client-side connection: decodes the world handshake into a read-only
    /// <see cref="ClientWorldModel"/>, buffers incoming snapshots per vessel and
    /// interpolates them (NET-4), sends warp request/approve commands up, and —
    /// for M1 — occupies stations and sends pilot input. The server is the sole
    /// authority (NET-1); inputs are applied only if the server accepts them.
    ///
    /// Decoded messages are also surfaced via <see cref="HandshakeReceived"/> /
    /// <see cref="SnapshotReceived"/> so the M1 <c>ClientFlightModel</c> can
    /// predict the controlled vessel and reconcile against snapshots.
    /// </summary>
    public sealed class ClientNetPeer
    {
        public ClientWorldModel World { get; } = new();
        public double ServerGameTime { get; private set; }
        public double InterpolationDelay { get; set; } = 0.1;

        /// <summary>Fired when the world handshake arrives (vessel list + game time).</summary>
        public event Action<WorldHandshakeMessage>? HandshakeReceived;
        /// <summary>Fired for each authoritative snapshot bundle.</summary>
        public event Action<SnapshotBundle>? SnapshotReceived;

        // --- VAB / Design channel (M3) ---
        public event Action<DesignSnapshotMessage>? DesignSnapshotReceived;
        public event Action<EditOpBroadcastMessage>? EditOpBroadcastReceived;
        public event Action<EditOpAckMessage>? EditOpAckReceived;
        public event Action<LockBroadcastMessage>? LockBroadcastReceived;
        public event Action<DesignLaunchedMessage>? DesignLaunchedReceived;

        public void JoinDesign(Construction.DesignId d) =>
            _transport.Send(DesignWireCodec.EncodeJoin(new JoinDesignMessage(d)));
        public void LeaveDesign(Construction.DesignId d) =>
            _transport.Send(DesignWireCodec.EncodeLeave(new LeaveDesignMessage(d)));
        public void SubmitEditOp(Construction.DesignId d, long tempId, Construction.EditOp op) =>
            _transport.Send(DesignWireCodec.EncodeSubmit(new EditOpSubmitMessage(d, tempId, op)));
        public void ClaimLock(Construction.DesignId d, Construction.NodeId n) =>
            _transport.Send(DesignWireCodec.EncodeClaimLock(new LockRequestMessage(d, n)));
        public void ReleaseLock(Construction.DesignId d, Construction.NodeId n) =>
            _transport.Send(DesignWireCodec.EncodeReleaseLock(new LockRequestMessage(d, n)));
        public void LaunchDesign(Construction.DesignId d) =>
            _transport.Send(DesignWireCodec.EncodeLaunch(new LaunchDesignMessage(d)));

        private readonly IClientTransport _transport;
        private readonly Dictionary<VesselId, VesselInterpolator> _interpolators = new();
        private readonly Dictionary<VesselId, ManeuverNode> _maneuverNodes = new();      // next node (cockpit)
        private readonly Dictionary<VesselId, IReadOnlyList<ManeuverNode>> _maneuverPlans = new(); // full chain (map)
        private static readonly IReadOnlyList<ManeuverNode> _noNodes = new ManeuverNode[0];
        private readonly Dictionary<VesselId, VesselPropulsion> _propulsion = new();
        private readonly Dictionary<VesselId, LinkState> _links = new();

        public ClientNetPeer(IClientTransport transport)
        {
            _transport = transport;
            _transport.Received += OnReceived;
        }

        public void Poll() => _transport.Poll();

        public void RequestWarp(double multiplier, WarpKind kind) =>
            _transport.Send(WireCodec.EncodeClientCommand(ClientCommand.RequestWarp(multiplier, kind)));

        public void ApproveWarp() =>
            _transport.Send(WireCodec.EncodeClientCommand(ClientCommand.ApproveWarp()));

        public void StopWarp() =>
            _transport.Send(WireCodec.EncodeClientCommand(ClientCommand.StopWarp()));

        /// <summary>Ask the server to occupy a station (ADR-0016). Pilot triggers promotion/resume.</summary>
        public void OccupyStation(VesselId vesselId, Station station) =>
            _transport.Send(WireCodec.EncodeClientCommand(ClientCommand.OccupyStation(vesselId, station)));

        /// <summary>Ask the server to fire the next stage (PHYS-8). Server checks Engineer authority.</summary>
        public void Stage(VesselId vesselId) =>
            _transport.Send(WireCodec.EncodeClientCommand(ClientCommand.Stage(vesselId)));

        /// <summary>Send a pilot input on the same channel as state (NET-1/NET-2).</summary>
        public void SendPilotInput(PilotInputMessage input) =>
            _transport.Send(WireCodec.EncodePilotInput(input));

        /// <summary>Request the server set/replace/clear a vessel's maneuver node
        /// (M6-T04, NAV-4). A proposal only — the server (Navigator gate) is the
        /// sole author (NAV-2); the authoritative node comes back in snapshots.</summary>
        public void SetManeuverNode(VesselId vesselId, ManeuverNode? node) =>
            _transport.Send(WireCodec.EncodeSetManeuverNode(new SetManeuverNodeMessage(vesselId, node)));

        /// <summary>Request replacing the vessel's whole maneuver-node plan (node
        /// chaining). A proposal only — the server (Navigator gate) is sole author.</summary>
        public void SetManeuverNodes(VesselId vesselId, IReadOnlyList<ManeuverNode> nodes) =>
            _transport.Send(WireCodec.EncodeSetManeuverNode(new SetManeuverNodeMessage(vesselId, nodes)));

        /// <summary>The vessel's replicated authoritative next (earliest) maneuver
        /// node, if any. Read by the cockpit burn guidance.</summary>
        public bool TryGetManeuverNode(VesselId id, out ManeuverNode node) =>
            _maneuverNodes.TryGetValue(id, out node);

        /// <summary>The vessel's replicated authoritative maneuver-node plan (the
        /// full chain), or empty. Read by the map view (NAV-4).</summary>
        public IReadOnlyList<ManeuverNode> ManeuverPlanOf(VesselId id) =>
            _maneuverPlans.TryGetValue(id, out var plan) ? plan : _noNodes;

        /// <summary>The vessel's replicated propulsion telemetry (fuel/mass/Isp),
        /// if any — for the cockpit fuel/Δv readout.</summary>
        public bool TryGetPropulsion(VesselId id, out VesselPropulsion propulsion) =>
            _propulsion.TryGetValue(id, out propulsion);

        /// <summary>The vessel's replicated authoritative link status (COMMS-1);
        /// blackout if unknown.</summary>
        public LinkState LinkOf(VesselId id) =>
            _links.TryGetValue(id, out var l) ? l : new LinkState(LinkStatus.Blackout, 0.0);

        /// <summary>Fired for each incoming in-game voice frame (COMMS-2).</summary>
        public event Action<VoiceMessage>? VoiceReceived;

        /// <summary>Send an in-game voice frame; the server relays it over the
        /// CommNet only while the sender is linked (COMMS-2).</summary>
        public void SendVoice(VoiceMessage frame) =>
            _transport.Send(WireCodec.EncodeVoice(frame));

        /// <summary>Interpolated render position of a vessel; false if none received yet.</summary>
        public bool TrySampleVessel(VesselId id, out Vector3d position)
        {
            if (_interpolators.TryGetValue(id, out var interp))
            {
                position = interp.Sample(ServerGameTime);
                return true;
            }
            position = Vector3d.Zero;
            return false;
        }

        private void OnReceived(byte[] data)
        {
            switch (WireCodec.PeekType(data))
            {
                case MessageType.Handshake:
                    var handshake = WireCodec.DecodeHandshake(data);
                    World.ApplyHandshake(handshake);
                    ServerGameTime = handshake.GameTimeSeconds;
                    HandshakeReceived?.Invoke(handshake);
                    break;

                case MessageType.Snapshot:
                    var bundle = WireCodec.DecodeSnapshot(data);
                    ServerGameTime = bundle.GameTime;
                    foreach (var snap in bundle.Vessels)
                    {
                        if (!_interpolators.TryGetValue(snap.VesselId, out var interp))
                        {
                            interp = new VesselInterpolator { InterpolationDelay = InterpolationDelay };
                            _interpolators[snap.VesselId] = interp;
                        }
                        interp.OnSnapshot(snap);

                        // Surface the replicated authoritative maneuver node (NAV-4).
                        if (snap.ManeuverNode is ManeuverNode node) _maneuverNodes[snap.VesselId] = node;
                        else _maneuverNodes.Remove(snap.VesselId);

                        // Surface propulsion telemetry for the cockpit HUD.
                        if (snap.Propulsion is VesselPropulsion prop) _propulsion[snap.VesselId] = prop;
                        else _propulsion.Remove(snap.VesselId);

                        // Surface the authoritative link status (COMMS-1).
                        _links[snap.VesselId] = snap.Link;
                    }
                    // Rebuild the full maneuver-node plans from the bundle (node
                    // chaining, NAV-4): only vessels with a plan appear in Plans.
                    _maneuverPlans.Clear();
                    foreach (var kv in bundle.Plans) _maneuverPlans[kv.Key] = kv.Value;
                    SnapshotReceived?.Invoke(bundle);
                    break;

                case MessageType.Voice:
                    VoiceReceived?.Invoke(WireCodec.DecodeVoice(data));
                    break;

                case MessageType.DesignSnapshot:
                    DesignSnapshotReceived?.Invoke(DesignWireCodec.DecodeSnapshot(data));
                    break;
                case MessageType.EditOpBroadcast:
                    EditOpBroadcastReceived?.Invoke(DesignWireCodec.DecodeBroadcast(data));
                    break;
                case MessageType.EditOpAck:
                    EditOpAckReceived?.Invoke(DesignWireCodec.DecodeAck(data));
                    break;
                case MessageType.LockBroadcast:
                    LockBroadcastReceived?.Invoke(DesignWireCodec.DecodeLockBroadcast(data));
                    break;
                case MessageType.DesignLaunched:
                    DesignLaunchedReceived?.Invoke(DesignWireCodec.DecodeLaunched(data));
                    break;
            }
        }
    }
}
