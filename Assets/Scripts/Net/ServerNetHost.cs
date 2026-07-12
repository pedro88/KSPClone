#nullable enable annotations

using System.Collections.Generic;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;

namespace KSPClone.Net
{
    /// <summary>
    /// Glues a transport to the authoritative <see cref="ServerSimulation"/>:
    /// on peer connect it registers a player and sends the world handshake; it
    /// routes inbound client commands (warp request/approve) into the sim by
    /// the peer's player id; and it broadcasts each emitted snapshot bundle to
    /// every connected peer. Transport-agnostic (loopback or LiteNetLib).
    /// </summary>
    public sealed class ServerNetHost
    {
        private readonly IServerTransport _transport;
        private readonly ServerSimulation _sim;
        private readonly ServerVabHost _vab;
        private readonly Dictionary<int, PlayerId> _peerToPlayer = new();
        private readonly Dictionary<PlayerId, int> _playerToPeer = new();

        public ServerNetHost(IServerTransport transport, ServerSimulation sim,
            KSPClone.Construction.IDesignPersistence? designPersistence = null)
        {
            _transport = transport;
            _sim = sim;
            _vab = new ServerVabHost(sim, SendToPlayer, designPersistence);
            _transport.PeerConnected += OnPeerConnected;
            _transport.PeerDisconnected += OnPeerDisconnected;
            _transport.Received += OnReceived;
            _sim.SnapshotEmitted += OnSnapshot;
        }

        private void SendToPlayer(System.Guid player, byte[] bytes)
        {
            if (_playerToPeer.TryGetValue(new PlayerId(player), out var peer))
                _transport.Send(peer, bytes);
        }

        public void Poll() => _transport.Poll();

        private void OnPeerConnected(int peerId)
        {
            var (session, handshake) = _sim.Connect();
            _peerToPlayer[peerId] = session.Id;
            _playerToPeer[session.Id] = peerId;
            _transport.Send(peerId, WireCodec.EncodeHandshake(handshake));
        }

        private void OnPeerDisconnected(int peerId)
        {
            if (!_peerToPlayer.TryGetValue(peerId, out var pid)) return;
            _vab.OnPlayerDisconnect(pid.Value);
            _sim.Disconnect(pid);
            _peerToPlayer.Remove(peerId);
            _playerToPeer.Remove(pid);
        }

        private void OnReceived(int peerId, byte[] data)
        {
            if (!_peerToPlayer.TryGetValue(peerId, out var pid)) return;

            switch (WireCodec.PeekType(data))
            {
                case MessageType.ClientCommand:
                    DispatchCommand(pid, WireCodec.DecodeClientCommand(data));
                    break;
                case MessageType.PilotInput:
                    // Authority is checked server-side against the Pilot occupant (ADR-0016).
                    _sim.SubmitPilotInput(pid, WireCodec.DecodePilotInput(data));
                    break;
                case MessageType.SetManeuverNode:
                    // Navigator authority + future-time gate enforced in the sim (NAV-2).
                    var mn = WireCodec.DecodeSetManeuverNode(data);
                    _sim.SubmitManeuverNodes(pid, mn.VesselId, mn.Nodes);
                    break;
                case MessageType.Voice:
                    // In-game voice (COMMS-2): relay only if the sender is linked
                    // (server-authoritative sender gate); recipients play only
                    // while their own vessel is linked (client-side, first cut).
                    var vm = WireCodec.DecodeVoice(data);
                    if (_sim.Blackout.IsAvailable(vm.SenderVesselId, NetworkedCapability.InGameComms))
                        foreach (var other in _peerToPlayer.Keys)
                            if (other != peerId) _transport.Send(other, data);
                    break;
                default:
                    // Design/VAB channel (tags 5–14) — routed to the construction host.
                    _vab.Handle(pid.Value, data);
                    break;
            }
        }

        private void DispatchCommand(PlayerId pid, ClientCommand cmd)
        {
            switch (cmd.Type)
            {
                case ClientCommandType.RequestWarp:
                    _sim.RequestWarp(new WarpRequest(pid, cmd.Multiplier, cmd.Kind));
                    break;
                case ClientCommandType.ApproveWarp:
                    _sim.ApproveWarp(pid);
                    break;
                case ClientCommandType.StopWarp:
                    _sim.StopWarp(pid);
                    break;
                case ClientCommandType.OccupyStation:
                    _sim.OccupyStation(pid, cmd.VesselId, cmd.Station);
                    break;
                case ClientCommandType.Stage:
                    _sim.RequestStage(pid, cmd.VesselId);
                    break;
            }
        }

        private void OnSnapshot(SnapshotBundle bundle)
        {
            if (_peerToPlayer.Count == 0) return;
            var bytes = WireCodec.EncodeSnapshot(bundle);
            foreach (var peerId in _peerToPlayer.Keys)
                _transport.Send(peerId, bytes);
        }
    }
}
