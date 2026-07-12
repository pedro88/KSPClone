using UnityEngine;
using KSPClone.SimCore;
using KSPClone.SimCore.Comms;
using KSPClone.Net;
using KSPClone.Persistence;

namespace KSPClone.Server
{
    /// <summary>
    /// Unity host for the authoritative server (Constitution Art. 1). Assembles
    /// the engine-agnostic <see cref="ServerSimulation"/> spine, restores or seeds
    /// the world from Postgres, wires write-through persistence, and drives the
    /// fixed-step sim from the host update loop (Art. 2).
    /// </summary>
    public sealed class ServerBootstrap : MonoBehaviour
    {
        [SerializeField]
        private string _connectionString =
            "Host=localhost;Port=5433;Username=greenu;Password=greenu;Database=greenu";

        [SerializeField] private int _port = 9050;

        // Flight-sandbox aid (not a spec behaviour): park the demo craft far
        // enough out (~50 Earth radii) that gravity is ~0.004 m/s² — negligible
        // — and zero its orbital velocity on promotion, so it begins genuinely
        // at rest and stays put until you throttle. The client draws a visual
        // launch pad under it. Ignored when _demoStartOnSurface is on. Off → real orbit.
        [SerializeField] private bool _demoStartAtRest = true;

        // Surface launch (M2.5-T02, PHYS-7, ADR-0018): seed the craft resting on
        // Earth's surface at the +Y pole and spawn a static ground pad under it on
        // promotion, so it holds real weight (~9.82 m/s²). Takes precedence over
        // _demoStartAtRest. Off → the far-out at-rest sandbox above.
        [SerializeField] private bool _demoStartOnSurface = true;
        private bool _surfaceMode;
        // Ground pads keyed by vessel — the seed craft AND any vessel launched
        // from the VAB that promotes near the surface each get one (M3 launch).
        private readonly System.Collections.Generic.Dictionary<VesselId, SurfaceGroundBody> _grounds = new();

        public ServerSimulation Sim { get; private set; }

        // Home planet the world boots on (from the star-system content's
        // "home": true flag — Verdane in v1.1). The seed craft spawns on its
        // equator; surface-contact checks use its physical radius.
        private CelestialBodyId _homeBody;
        private double _homeRadius;

        private WorldRepository _repo;
        private DesignStore _designStore; // VAB Design durability (M3-T05); null when DB unreachable
        private PersistenceEventSink _persistence;
        private LiteNetLibServerTransport _transport;
        private ServerNetHost _host;

        // Active-physics Unity column (M1-T21, ADR-0014 §1, ADR-0012).
        private UnityBubbleHost _bubbleHost;
        private BubbleIntegrator _integrator;
        private ServerVesselBodies _vesselBodies;

        private void Awake()
        {
            // Headless dedicated server: keep ticking unfocused and don't throttle
            // the host loop to a (non-existent) display. The sim cadence is the
            // fixed-step accumulator (Art. 2), so a 60 fps host loop is plenty.
            Application.runInBackground = true;
            if (Application.isBatchMode)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
                Debug.Log("[server] batchmode: headless dedicated server (no renderer)");
            }

            var system = LoadStarSystem();
            _homeBody = system.HomeBody;
            _homeRadius = system.Registry.Get(_homeBody).Radius;
            var world = RestoreOrSeed(system.Registry);

            // Pin the seed craft's spawn orbit to a body in the CURRENT registry
            // BEFORE constructing ServerSimulation — its ctor scans SOI, and a
            // world restored from a prior body set can carry a stale parent
            // (e.g. the Earth-demo 'Planet', absent from Hélia) that would crash
            // the scan. The velocity-zero + ground-pad promotion hook is wired
            // after Sim exists (below), since it needs Sim.Promotion.
            if (_demoStartOnSurface) PinSeedOrbit(world, surface: true);
            else if (_demoStartAtRest) PinSeedOrbit(world, surface: false);

            Sim = new ServerSimulation(world);
            // Seed a CommNet ground station at the launch site (home planet +Y
            // pole, where the seed craft spawns) so a craft on/near the pad is
            // linked, and goes to blackout behind the planet (COMMS-1).
            Sim.CommNet.Add("home", _homeBody, new Vector3d(0.0, _homeRadius, 0.0),
                new AntennaSpec(1e9, 1.0, relayCapable: true));
            WireActivePhysics();
            WirePersistence();

            if (_demoStartOnSurface) { _surfaceMode = true; Sim.Promotion.VesselPromoted += OnDemoPromoted; }
            else if (_demoStartAtRest) Sim.Promotion.VesselPromoted += OnDemoPromoted;

            _transport = new LiteNetLibServerTransport();
            _transport.Start(_port);
            _host = new ServerNetHost(_transport, Sim, _designStore);

            Debug.Log($"[server] spine up: {world.Vessels.Count} vessel(s), " +
                      $"gameTime={world.Clock.GameTimeSeconds:F1}, " +
                      $"persistence={(_repo is null ? "off" : "on")}, listening on :{_port}, authoritative=true");
        }

        private void Update()
        {
            Sim.Advance(Time.unscaledDeltaTime);
            _host.Poll();
        }

        private void OnDestroy()
        {
            if (Sim?.Promotion != null) Sim.Promotion.VesselPromoted -= OnDemoPromoted;
            foreach (var g in _grounds.Values) if (g != null) Destroy(g.gameObject);
            _vesselBodies?.Dispose();
            _bubbleHost?.Dispose();
            _transport?.Dispose();
        }

        // Pin the seed craft's spawn orbit onto the home planet, re-parenting it
        // there (a restored world may carry a stale parent from an older body
        // set). Two demo modes:
        //   surface=true  — resting on the home planet's equator (ADR-0018),
        //     surface radius, real gravity (~9.81 m/s² on Verdane); a static
        //     ground pad spawned on promotion holds its weight.
        //   surface=false — a circular element ~50 home radii out, where gravity
        //     is negligible (floats at rest, throttle is the only force). Still
        //     inside the home SOI so it stays on-rails.
        // Velocity is zeroed on promotion (OnDemoPromoted); the orbit is only
        // the pre-promotion placeholder that fixes the spawn point. Epoch is the
        // current game time so a world restored at a later clock stays put.
        private void PinSeedOrbit(SimWorld world, bool surface)
        {
            if (!world.Vessels.TryGetValue(WorldSeed.SeedVesselId, out var v)) return;
            double t = world.Clock.GameTimeSeconds;
            v.Orbit = surface
                ? WorldSeed.CreateSurfaceVessel(_homeBody, _homeRadius, t).Orbit
                : new Orbit(_homeRadius * 50.0, 0.0, 0.0, 0.0, 0.0, 0.0, t, _homeBody);
        }

        private void OnDemoPromoted(PromotionEvent e)
        {
            // Any vessel promoted near a surface (the seed craft or one launched
            // from the VAB) starts at rest on a ground pad. Off-surface promotions
            // (e.g. the 50-Earth-radii at-rest sandbox) keep the old seed-only
            // zeroing and get no pad.
            bool nearSurface = _surfaceMode && IsNearSurface(e.WorldPosition);
            bool zero = nearSurface || (!_surfaceMode && e.VesselId.Equals(WorldSeed.SeedVesselId));
            if (zero && _vesselBodies != null && _vesselBodies.TryGetBody(e.VesselId, out var body) && body != null)
            {
                body.Body.linearVelocity = Vector3.zero;
                body.Body.angularVelocity = Vector3.zero;
            }
            if (nearSurface) SpawnGroundUnder(e);
        }

        // Within ~2 km of the home planet's surface, in the world frame.
        private bool IsNearSurface(Vector3d worldPos)
        {
            if (Sim?.World?.Bodies is null) return false;
            var home = Sim.World.Bodies.WorldPositionOf(_homeBody, Sim.World.Clock.GameTimeSeconds);
            return (worldPos - home).Length - _homeRadius < 2000.0;
        }

        // Create the static ground pad in the promoted craft's bubble scene,
        // top face at the surface directly beneath it (ADR-0018 §1/§4).
        private void SpawnGroundUnder(PromotionEvent e)
        {
            if (_grounds.ContainsKey(e.VesselId)) return; // one pad per vessel
            if (_bubbleHost == null) return;
            if (!Sim.Bubbles.TryGet(e.BubbleId, out var bubble)) return;
            var scene = _bubbleHost.TryGetScene(e.BubbleId);
            if (!scene.HasValue) return;

            var origin = bubble.GlobalOrigin;
            var craftLocal = new Vector3(
                (float)(e.WorldPosition.X - origin.X),
                (float)(e.WorldPosition.Y - origin.Y),
                (float)(e.WorldPosition.Z - origin.Z));
            _grounds[e.VesselId] = SurfaceGroundFactory.Create(scene.Value, craftLocal);
        }

        // Stand up the active-physics column: seed the demo craft's mass/engines,
        // allocate a PhysicsScene per bubble, and inject the PhysX integrator as
        // the simulation's IBubbleStepper (ADR-0014 §1).
        private void WireActivePhysics()
        {
            Sim.Masses.Set(WorldSeed.SeedVesselId, WorldSeed.CreateMass());
            // Surface-launch demo aid: the spec seed craft has TWR ~1.2 and only
            // ~2.7 km/s Δv, so it can barely lift off and can't escape Earth —
            // frustrating for a hand-flying test. Give the sandbox an arcade
            // engine (TWR ~4, ~15 km/s Δv) so liftoff is punchy and escape is
            // reachable. Not a spec behaviour; realistic seed stays in WorldSeed.
            Sim.Engines.Set(WorldSeed.SeedVesselId,
                _demoStartOnSurface ? CreateDemoLaunchEngines() : WorldSeed.CreateEngines());

            _bubbleHost = new UnityBubbleHost(Sim.Bubbles);
            var floatingOrigin = new FloatingOriginManager();
            _integrator = new BubbleIntegrator(
                Sim.World, Sim.Bubbles, _bubbleHost, floatingOrigin, Sim.Engines, Sim.Masses);
            Sim.SetBubbleStepper(new BubbleIntegratorStepper(_integrator));
            _vesselBodies = new ServerVesselBodies(Sim, _bubbleHost);

            // Surface the staging event (PHYS-8) so it's visible in the editor
            // console — the split itself is engine-agnostic in StagingController.
            Sim.Staging.VesselStaged += e => Debug.Log(
                $"[server] staged {e.RemainingVesselId} → dropped {e.JettisonedMassKg / 1000.0:F2} t " +
                $"as vessel {e.JettisonedVesselId} (remaining {e.RemainingMassKg / 1000.0:F2} t)");
        }

        // Arcade launch engine for the surface demo (see WireActivePhysics).
        // 200 kN on the 5 t craft → TWR ~4; Isp 1000 s + 4 t propellant →
        // ~15 km/s Δv (Earth escape is 11.2 km/s). Thrust up the vessel +Y.
        private static EngineModule[] CreateDemoLaunchEngines() => new[]
        {
            new EngineModule(
                name: "demo-launch",
                thrustNewtons: 200_000.0,
                ispSeconds: 1_000.0,
                mountLocal: new Vector3d(0.0, -2.0, 0.0),
                thrustDirLocal: new Vector3d(0.0, 1.0, 0.0),
                propellantKg: 4_000.0),
        };

        private SimWorld RestoreOrSeed(BodyRegistry bodies)
        {
            try
            {
                _repo = new WorldRepository(_connectionString);
                _repo.Migrate();
                return new WorldRestorer(_repo).RestoreOrSeed(bodies, SeedHomeSurface);
            }
            catch (System.Exception e)
            {
                // No DB reachable: run the living universe in-memory (no durability).
                Debug.LogWarning($"[server] Postgres unavailable ({e.Message}); seeding in-memory, persistence disabled.");
                _repo = null;
                _designStore = null;
                var world = new SimWorld(bodies);
                SeedHomeSurface(world);
                return world;
            }
        }

        // Load the authoritative star system from StreamingAssets (Constitution
        // Art. 1 — the server owns the body set). Replaces the WorldSeed demo
        // Sun/Earth/Moon triple with the real Hélia system content.
        private StarSystemLoader.Result LoadStarSystem()
        {
            var path = System.IO.Path.Combine(
                Application.streamingAssetsPath, StarSystemLoader.ContentFileName);
            var system = StarSystemLoader.LoadFromFile(path);
            Debug.Log($"[server] star system loaded: {system.LoadedBodies.Count} bodies, " +
                      $"home={system.HomeBody}");
            return system;
        }

        // Seed the demo craft resting on the home planet's equator (bootstrap
        // callback for WorldRestorer / fresh in-memory world). The epoch is the
        // current game time so the pre-promotion placeholder element pins the
        // craft at the spawn point; velocity is zeroed on promotion.
        private void SeedHomeSurface(SimWorld world) =>
            world.RegisterVessel(WorldSeed.CreateSurfaceVessel(
                _homeBody, _homeRadius, world.Clock.GameTimeSeconds));

        private void WirePersistence()
        {
            if (_repo is null) return;
            _persistence = new PersistenceEventSink(_repo, Sim.World);
            Sim.VesselReParented += _persistence.OnSoiTransition;
            Sim.WarpCommitted += _persistence.OnWarpCommit;
        }
    }
}
