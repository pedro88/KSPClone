#nullable enable annotations

using System;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Immutable gravitational body. Stores μ (GM), SOI radius, physical
    /// (surface) radius, parent id, and its own orbit around the parent for
    /// world-frame position lookup. All values in SI (metres, seconds, m³/s²).
    /// </summary>
    public sealed class CelestialBody
    {
        public CelestialBodyId Id { get; }
        public string Name { get; }
        public double GravParameterMu { get; }
        public double SoiRadius { get; }
        /// <summary>Physical (surface) radius in metres. 0 = unknown/unset.
        /// Used for surface spawn/contact and presentation sizing, never for
        /// on-rails propagation (that reads μ and SOI only).</summary>
        public double Radius { get; }
        public CelestialBodyId? ParentId { get; }
        public Orbit? OrbitAroundParent { get; }

        public CelestialBody(
            CelestialBodyId id,
            string name,
            double gravParameterMu,
            double soiRadius,
            CelestialBodyId? parentId = null,
            Orbit? orbitAroundParent = null,
            double radius = 0.0)
        {
            if (gravParameterMu <= 0.0) throw new ArgumentOutOfRangeException(nameof(gravParameterMu), "μ must be positive.");
            if (soiRadius <= 0.0) throw new ArgumentOutOfRangeException(nameof(soiRadius), "SOI radius must be positive.");
            if (radius < 0.0) throw new ArgumentOutOfRangeException(nameof(radius), "radius must be non-negative.");

            Id = id;
            Name = name ?? throw new ArgumentNullException(nameof(name));
            GravParameterMu = gravParameterMu;
            SoiRadius = soiRadius;
            Radius = radius;
            ParentId = parentId;
            OrbitAroundParent = orbitAroundParent;
        }
    }
}