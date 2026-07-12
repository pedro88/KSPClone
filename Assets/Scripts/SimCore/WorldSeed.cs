using System;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Deterministic M0 world seed: a Sun–Earth–Moon system plus one vessel on
    /// a transfer orbit whose apoapsis meets the Moon's SOI, so the warp
    /// auto-limit has a real POI to stop on. Deterministic (fixed vessel id,
    /// fixed elements) so a restored world matches the seeded one (PERSIST-3).
    /// </summary>
    public static class WorldSeed
    {
        public const double SunMu           = 1.32712440018e20;
        public const double SunRadius       = 6.957e8;
        public const double EarthMu         = 3.986004418e14;
        public const double MoonMu          = 4.9048695e12;
        public const double EarthRadius     = 6_371_000.0;
        public const double MoonRadius      = 1_737_000.0;
        public const double EarthSoiRadius  = 924_000_000.0;
        public const double MoonOrbitRadius = 384_400_000.0;
        public const double MoonSoiRadius   = 66_100_000.0;
        public const double EarthOrbitRadius = 1.495978707e11;

        public static readonly VesselId SeedVesselId =
            new(new Guid("00000000-0000-0000-0000-000000000001"));

        public static BodyRegistry CreateBodies() => new(new[]
        {
            // Sun anchors the system at the Root sentinel; it never acts as a
            // SOI target for vessels, so its SOI is effectively unbounded
            // (no vessel will ever reach it on rails). +∞ is the sentinel.
            new CelestialBody(CelestialBodyId.Sun, "Sun", SunMu, double.PositiveInfinity, CelestialBodyId.Root,
                radius: SunRadius),
            new CelestialBody(CelestialBodyId.Planet, "Earth", EarthMu, EarthSoiRadius, CelestialBodyId.Sun,
                new Orbit(EarthOrbitRadius, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Sun), radius: EarthRadius),
            new CelestialBody(CelestialBodyId.Moon, "Moon", MoonMu, MoonSoiRadius, CelestialBodyId.Planet,
                new Orbit(MoonOrbitRadius, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Planet), radius: MoonRadius),
        });

        public static Vessel CreateVessel()
        {
            const double encounterTime = 200_000.0;
            var moonMeanMotion = Math.Sqrt(EarthMu / (MoonOrbitRadius * MoonOrbitRadius * MoonOrbitRadius));
            var moonAngle = moonMeanMotion * encounterTime;
            var peri = EarthRadius + 300_000.0;
            var apo  = MoonOrbitRadius - MoonSoiRadius * 0.5;
            var a = 0.5 * (peri + apo);
            var e = (apo - peri) / (apo + peri);
            var meanMotion = Math.Sqrt(EarthMu / (a * a * a));
            var argp = KeplerPropagator.WrapTwoPi(moonAngle - Math.PI);
            var m0   = KeplerPropagator.WrapTwoPi(Math.PI - meanMotion * encounterTime);
            return new Vessel(SeedVesselId, new Orbit(a, e, 0.0, 0.0, argp, m0, 0.0, CelestialBodyId.Planet));
        }

        /// <summary>Registers the seed vessel into a world (bootstrap callback for WorldRestorer).</summary>
        public static void Seed(SimWorld world) => world.RegisterVessel(CreateVessel());

        // --- Surface launch (M2.5-T02, ADR-0018) ---
        // Half-height of the seed craft; it rests with its centre this far above
        // the ground plane, so the spawn radius clears Earth's surface by exactly
        // one half-height and the capsule starts in contact, not falling.
        public const double PadHalfHeight = 2.0;
        public const double SurfaceSpawnRadius = EarthRadius + PadHalfHeight;

        /// <summary>
        /// Seed elements for a craft resting on Earth's surface at the body's
        /// +Y pole (ADR-0018 §3). Circular (e=0), equatorial (i=0, Ω=0) so the
        /// orbital plane is world-XY; argp=π/2 with M0=0 rotates the epoch point
        /// to Earth-frame (0, r, 0). Result: world radial-up = world +Y, letting
        /// the untumbled client presentation stand. Velocity is zeroed on
        /// promotion (ServerBootstrap.OnDemoPromoted), so the "orbit" is only the
        /// pre-promotion placeholder that fixes the spawn point.
        /// </summary>
        public static Vessel CreateSurfaceVessel() =>
            CreateSurfaceVessel(CelestialBodyId.Planet, EarthRadius, 0.0);

        /// <summary>
        /// Surface-resting seed elements for an arbitrary body (used when the
        /// world boots on the real star system's home planet rather than the
        /// Earth demo). Circular, equatorial (i=0, Ω=0) so the orbit plane is
        /// world-XY; argp=π/2 with M0=0 rotates the epoch point to body-frame
        /// (0, r, 0) — a point on the body's equator, radial-up = world +Y.
        /// <paramref name="surfaceRadius"/> is the body's physical radius; the
        /// craft rests one <see cref="PadHalfHeight"/> above it. Velocity is
        /// zeroed on promotion (ServerBootstrap), so this "orbit" is only the
        /// pre-promotion placeholder that fixes the spawn point.
        /// </summary>
        public static Vessel CreateSurfaceVessel(
            CelestialBodyId body, double surfaceRadius, double epochGameTime) =>
            new(SeedVesselId, new Orbit(
                semiMajorAxis: surfaceRadius + PadHalfHeight,
                eccentricity: 0.0,
                inclination: 0.0,
                longitudeOfAscendingNode: 0.0,
                argumentOfPeriapsis: Math.PI / 2.0,
                meanAnomalyAtEpoch: 0.0,
                epochGameTime: epochGameTime,
                parentBody: body));

        // --- Demo-craft propulsion + mass (M1 Slice 1.6, ADR-0016) ---
        // Flat spec until the M3 build system emits part trees. A single
        // upper-stage-ish craft: ~5 t wet, one 60 kN / 300 s engine.

        public const double SeedWetMassKg = 5_000.0;
        public const double SeedPropellantKg = 3_000.0;
        public const double SeedEngineThrustN = 60_000.0;
        public const double SeedEngineIspS = 300.0;

        /// <summary>Total mass + a diagonal inertia tensor for the seed vessel.</summary>
        public static RigidVesselMass CreateMass() =>
            new(SeedWetMassKg, ix: 8_000.0, iy: 8_000.0, iz: 8_000.0);

        /// <summary>
        /// The seed vessel's engine set: one main engine thrusting along
        /// the vessel's local +Y, mounted below the centre of mass.
        /// </summary>
        public static EngineModule[] CreateEngines() => new[]
        {
            new EngineModule(
                name: "main",
                thrustNewtons: SeedEngineThrustN,
                ispSeconds: SeedEngineIspS,
                mountLocal: new Vector3d(0.0, -2.0, 0.0),
                thrustDirLocal: new Vector3d(0.0, 1.0, 0.0),
                propellantKg: SeedPropellantKg),
        };
    }
}
