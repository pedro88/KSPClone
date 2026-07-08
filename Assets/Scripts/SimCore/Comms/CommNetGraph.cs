#nullable enable annotations

using System;
using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// The CommNet graph at one evaluation tick (M4-T01, COMMS-1): every
    /// always-on ground station plus every vessel advertising an antenna, each
    /// as a <see cref="CommNode"/> at its world position for the given
    /// game-time. Nodes only here — edge/reachability evaluation is M4-T02.
    ///
    /// Assembled on the fixed-step scheduler (Constitution Art. 2), throttled to
    /// the snapshot cadence rather than every 60 Hz physics tick.
    /// </summary>
    public sealed class CommNetGraph
    {
        public IReadOnlyDictionary<string, CommNode> Nodes { get; }

        public CommNetGraph(IReadOnlyDictionary<string, CommNode> nodes) => Nodes = nodes;

        /// <summary>
        /// Build the graph from the ground stations and the vessels that
        /// advertise an antenna (<paramref name="antennaOf"/> returns null for a
        /// vessel with no comms gear). Positions come from the closed-form body
        /// propagator / the vessel's cached world state, so it is valid under
        /// on-rails warp (ORBIT-2).
        /// </summary>
        public static CommNetGraph Assemble(
            GroundStationRegistry stations,
            IEnumerable<Vessel> vessels,
            BodyRegistry bodies,
            double gameTime,
            Func<Vessel, AntennaSpec?> antennaOf)
        {
            var nodes = new Dictionary<string, CommNode>();

            foreach (var s in stations.Stations)
            {
                var id = "gs:" + s.Id;
                nodes[id] = new CommNode(id, CommNodeKind.GroundStation,
                    stations.WorldPositionOf(s, bodies, gameTime), s.Antenna, null);
            }

            foreach (var v in vessels)
            {
                if (antennaOf(v) is not AntennaSpec spec) continue;
                var id = "v:" + v.Id.Value;
                var kind = spec.RelayCapable ? CommNodeKind.RelayVessel : CommNodeKind.EndpointVessel;
                nodes[id] = new CommNode(id, kind, VesselWorldPosition(v, bodies, gameTime), spec, v.Id);
            }

            return new CommNetGraph(nodes);
        }

        /// <summary>World-frame position of a vessel: the cached tick value when
        /// present, else the closed-form on-rails position at the game-time.</summary>
        public static Vector3d VesselWorldPosition(Vessel v, BodyRegistry bodies, double gameTime)
        {
            if (v.CachedWorldPosition is Vector3d cached) return cached;
            var parent = bodies.WorldPositionOf(v.Orbit.ParentBody, gameTime);
            var (pos, _) = KeplerPropagator.StateAt(v.Orbit, gameTime, bodies);
            return parent + pos;
        }
    }
}
