#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>A fixed surface station: a body-frame offset on its body plus an antenna.</summary>
    public readonly struct GroundStation
    {
        public string Id { get; }
        public CelestialBodyId Body { get; }
        /// <summary>Offset from the body centre in the world frame (no body rotation is modelled), ~body radius.</summary>
        public Vector3d BodyFrameOffset { get; }
        public AntennaSpec Antenna { get; }

        public GroundStation(string id, CelestialBodyId body, Vector3d bodyFrameOffset, AntennaSpec antenna)
        {
            Id = id; Body = body; BodyFrameOffset = bodyFrameOffset; Antenna = antenna;
        }
    }

    /// <summary>
    /// The always-on surface stations of the CommNet (M4-T01, COMMS-1), seeded
    /// from world config (home-body stations). Their world position is the
    /// body's world position at <paramref name="gameTime"/> plus the fixed
    /// body-frame offset — valid under on-rails warp since it reuses the
    /// closed-form body propagation (ORBIT-2).
    /// </summary>
    public sealed class GroundStationRegistry
    {
        private readonly List<GroundStation> _stations = new();
        public IReadOnlyList<GroundStation> Stations => _stations;

        public void Add(GroundStation station) => _stations.Add(station);

        public void Add(string id, CelestialBodyId body, Vector3d bodyFrameOffset, AntennaSpec antenna) =>
            _stations.Add(new GroundStation(id, body, bodyFrameOffset, antenna));

        public Vector3d WorldPositionOf(GroundStation station, BodyRegistry bodies, double gameTime) =>
            bodies.WorldPositionOf(station.Body, gameTime) + station.BodyFrameOffset;
    }
}
