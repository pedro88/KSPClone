#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KSPClone.Construction
{
    /// <summary>
    /// Builds the VAB <see cref="PartCatalog"/> from the content file
    /// (content/config/rocket_parts_v1.3.json), replacing the hard-coded
    /// <see cref="StockParts"/> demo library. Reads only what the VAB needs
    /// today (mass, propulsion, geometry, attach nodes); failure/wear/spare
    /// data stays in content until the reliability slice lands.
    ///
    /// Unit conversions at the content boundary — SimCore stays SI:
    ///   mass_dry/mass_wet: tonnes -> kg · thrust: kN -> N ·
    ///   fuel_units/solid_fuel_units: 1 unit = 5 kg (content meta).
    /// SRBs map to engine + built-in propellant, which
    /// <see cref="DesignStats"/>/<see cref="StagedStats"/> already model.
    /// </summary>
    public static class PartCatalogLoader
    {
        private const double TonnesToKg = 1000.0;
        private const double KiloNewtonsToNewtons = 1000.0;
        private const double KgPerFuelUnit = 5.0;

        public sealed class Result
        {
            public PartCatalog Catalog { get; }
            public IReadOnlyList<PartTypeId> LoadedParts { get; }
            public Result(PartCatalog catalog, IReadOnlyList<PartTypeId> loaded)
            { Catalog = catalog; LoadedParts = loaded; }
        }

        public static Result LoadFromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var types = new List<PartType>();
            var ids = new List<PartTypeId>();

            foreach (var p in root.GetProperty("parts").EnumerateArray())
            {
                var idStr = p.GetProperty("id").GetString()
                    ?? throw new FormatException("part without id");
                var id = new PartTypeId(idStr);

                var category = p.GetProperty("category").GetString() ?? "unknown";
                var dryKg = p.GetProperty("mass_dry").GetDouble() * TonnesToKg;

                // Propellant: liquid tanks carry fuel_units, SRBs solid_fuel_units.
                double propellantKg = 0.0;
                if (p.TryGetProperty("fuel_units", out var fu))
                    propellantKg = fu.GetDouble() * KgPerFuelUnit;
                else if (p.TryGetProperty("solid_fuel_units", out var sfu))
                    propellantKg = sfu.GetDouble() * KgPerFuelUnit;

                // Engines (liquid and solid): vacuum figures — the VAB quotes
                // vacuum Δv; atmospheric curves belong to the flight model.
                double thrustN = 0.0, ispS = 0.0;
                if (p.TryGetProperty("thrust_vac", out var tv))
                {
                    thrustN = tv.GetDouble() * KiloNewtonsToNewtons;
                    ispS = p.GetProperty("isp_vac").GetDouble();
                }

                var geo = p.GetProperty("geometry");
                var height = geo.GetProperty("height_m").GetDouble();
                var radius = geo.GetProperty("radius_m").GetDouble();

                types.Add(new PartType(
                    id,
                    dryMassKg: dryKg,
                    attachPoints: ReadAttachPoints(p, height),
                    displayName: p.GetProperty("name").GetString() ?? idStr,
                    engineThrustN: thrustN,
                    engineIspS: ispS,
                    propellantKg: propellantKg,
                    heightM: height,
                    radiusM: radius,
                    category: category,
                    isStageSeparator: category == "structural" && idStr.StartsWith("decoupler", StringComparison.Ordinal),
                    costFunds: p.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDouble() : 0.0,
                    crashToleranceMs: p.TryGetProperty("crash_tolerance", out var ct) ? ct.GetDouble() : 0.0));
                ids.Add(id);
            }

            if (ids.Count == 0)
                throw new FormatException("no parts in content file");

            return new Result(new PartCatalog(types), ids);
        }

        /// <summary>
        /// Content attach_nodes ("top_S", "bottom_M", "radial") -> VAB attach
        /// points. Keys keep the VAB's existing vocabulary ("top"/"bottom",
        /// "radial-N") so <see cref="PartLayout"/> stacks flush at ±half-height;
        /// the size suffix is dropped for now — size compatibility gating is a
        /// VAB rule to add when radial building lands (A8).
        /// </summary>
        private static IReadOnlyList<AttachPoint> ReadAttachPoints(JsonElement part, double height)
        {
            var points = new List<AttachPoint>();
            int radialCount = 0;
            foreach (var node in part.GetProperty("attach_nodes").EnumerateArray())
            {
                var raw = node.GetString() ?? "";
                if (raw.StartsWith("top", StringComparison.Ordinal))
                    points.Add(new AttachPoint("top", new PartPose(0, +height / 2.0, 0, 0, 0, 0, 1)));
                else if (raw.StartsWith("bottom", StringComparison.Ordinal))
                    points.Add(new AttachPoint("bottom", new PartPose(0, -height / 2.0, 0, 0, 0, 0, 1)));
                else if (raw.StartsWith("radial", StringComparison.Ordinal))
                    points.Add(new AttachPoint($"radial-{++radialCount}", new PartPose(0, 0, 0, 0, 0, 0, 1)));
                else
                    throw new FormatException($"{part.GetProperty("id").GetString()}: unknown attach node '{raw}'");
            }
            return points;
        }
    }
}
