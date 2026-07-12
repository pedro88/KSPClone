#nullable enable annotations

namespace KSPClone.SimCore
{
    /// <summary>
    /// Replicated propulsion telemetry for the cockpit fuel / Δv readout: the
    /// vessel's remaining propellant, current total mass (decreases as fuel
    /// burns), thrust-weighted specific impulse, and current total thrust.
    /// Read-only presentation state stamped server-side each tick from the
    /// engine/mass registries; the client computes Δv = Isp·g₀·ln(mass /
    /// (mass − propellant)) and, for burn guidance (NAV-7), the maneuver-burn
    /// duration from <see cref="ThrustNewtons"/>.
    /// </summary>
    public readonly struct VesselPropulsion
    {
        public double PropellantKg { get; }
        public double MassKg { get; }
        public double IspSeconds { get; }
        /// <summary>Full-tank propellant, for the fuel-gauge fraction.</summary>
        public double CapacityKg { get; }
        /// <summary>Current total thrust (N), summed across the vessel's engines.</summary>
        public double ThrustNewtons { get; }

        public VesselPropulsion(double propellantKg, double massKg, double ispSeconds, double capacityKg, double thrustNewtons)
        {
            PropellantKg = propellantKg;
            MassKg = massKg;
            IspSeconds = ispSeconds;
            CapacityKg = capacityKg;
            ThrustNewtons = thrustNewtons;
        }
    }
}
