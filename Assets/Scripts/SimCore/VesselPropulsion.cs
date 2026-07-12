#nullable enable annotations

namespace KSPClone.SimCore
{
    /// <summary>
    /// Replicated propulsion telemetry for the cockpit fuel / Δv readout: the
    /// vessel's remaining propellant, current total mass (decreases as fuel
    /// burns), and thrust-weighted specific impulse. Read-only presentation
    /// state stamped server-side each tick from the engine/mass registries;
    /// the client computes Δv = Isp·g₀·ln(mass / (mass − propellant)).
    /// </summary>
    public readonly struct VesselPropulsion
    {
        public double PropellantKg { get; }
        public double MassKg { get; }
        public double IspSeconds { get; }
        /// <summary>Full-tank propellant, for the fuel-gauge fraction.</summary>
        public double CapacityKg { get; }

        public VesselPropulsion(double propellantKg, double massKg, double ispSeconds, double capacityKg)
        {
            PropellantKg = propellantKg;
            MassKg = massKg;
            IspSeconds = ispSeconds;
            CapacityKg = capacityKg;
        }
    }
}
