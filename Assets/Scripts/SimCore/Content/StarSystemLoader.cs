#nullable enable annotations

using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Builds a <see cref="BodyRegistry"/> from a star-system content file
    /// (content/config/star_system_v1.1.json). Reads ONLY the machine block
    /// (`sim` per body: SimCore field names, radians, SI, epochGameTime) and
    /// ignores the human-readable fields, so content authors can evolve
    /// those freely. The star maps to <see cref="CelestialBodyId.Root"/>:
    /// position pinned at the origin, μ stored for child propagation.
    ///
    /// Dependency note: System.Text.Json 8.0.0 is already vendored in
    /// Assets/Packages (Npgsql dependency, ADR-0011) — no new package.
    /// </summary>
    public static class StarSystemLoader
    {
        /// <summary>Content file name, resolved against the Unity host's
        /// StreamingAssets folder by Server/Client bootstrap.</summary>
        public const string ContentFileName = "star_system_v1.1.json";

        /// <summary>Load and parse the star system from a file on disk.</summary>
        public static Result LoadFromFile(string path) =>
            LoadFromJson(System.IO.File.ReadAllText(path));

        public sealed class Result
        {
            public BodyRegistry Registry { get; }
            public CelestialBodyId HomeBody { get; }
            public IReadOnlyList<CelestialBodyId> LoadedBodies { get; }

            public Result(BodyRegistry registry, CelestialBodyId homeBody, IReadOnlyList<CelestialBodyId> loaded)
            {
                Registry = registry; HomeBody = homeBody; LoadedBodies = loaded;
            }
        }

        public static Result LoadFromJson(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var bodies = new List<CelestialBody>();
            var loadedIds = new List<CelestialBodyId>();
            CelestialBodyId? home = null;

            // --- Star -> Root (origin, μ holder) ---
            var star = root.GetProperty("star");
            var starSim = star.GetProperty("sim");
            bodies.Add(new CelestialBody(
                CelestialBodyId.Root,
                star.GetProperty("name").GetString() ?? "Root",
                starSim.GetProperty("gravParameterMu").GetDouble(),
                starSim.GetProperty("soiRadius").GetDouble(),
                radius: RadiusOf(star)));

            // --- Bodies ---
            foreach (var b in root.GetProperty("bodies").EnumerateArray())
            {
                var idStr = b.GetProperty("id").GetString()
                    ?? throw new FormatException("body without id");
                var id = ParseBodyId(idStr);
                var sim = b.GetProperty("sim");
                var parentId = ParseBodyId(sim.GetProperty("parentId").GetString()
                    ?? throw new FormatException($"{idStr}: sim.parentId missing"));

                var o = sim.GetProperty("orbitAroundParent");
                var orbit = new Orbit(
                    semiMajorAxis: o.GetProperty("semiMajorAxis").GetDouble(),
                    eccentricity: o.GetProperty("eccentricity").GetDouble(),
                    inclination: o.GetProperty("inclination").GetDouble(),
                    longitudeOfAscendingNode: o.GetProperty("longitudeOfAscendingNode").GetDouble(),
                    argumentOfPeriapsis: o.GetProperty("argumentOfPeriapsis").GetDouble(),
                    meanAnomalyAtEpoch: o.GetProperty("meanAnomalyAtEpoch").GetDouble(),
                    epochGameTime: o.GetProperty("epochGameTime").GetDouble(),
                    parentBody: parentId);

                bodies.Add(new CelestialBody(
                    id,
                    b.GetProperty("name").GetString() ?? idStr,
                    sim.GetProperty("gravParameterMu").GetDouble(),
                    sim.GetProperty("soiRadius").GetDouble(),
                    parentId,
                    orbit,
                    radius: RadiusOf(b)));
                loadedIds.Add(id);

                if (b.TryGetProperty("home", out var homeFlag) && homeFlag.GetBoolean())
                {
                    if (home is not null)
                        throw new FormatException($"{idStr}: second body flagged home (already {home})");
                    home = id;
                }
            }

            // --- Referential integrity: every parent must be registered ---
            var known = new HashSet<CelestialBodyId>();
            foreach (var body in bodies) known.Add(body.Id);
            foreach (var body in bodies)
                if (body.ParentId is CelestialBodyId pid && !known.Contains(pid))
                    throw new FormatException($"{body.Name}: parent {pid} not in file");

            if (home is null)
                throw new FormatException("no body flagged \"home\": true");

            return new Result(new BodyRegistry(bodies), home.Value, loadedIds);
        }

        // Physical body radius (metres). Lives at the top level as `radius_m`
        // (not in the `sim` block) — it drives surface contact and presentation
        // sizing, never on-rails propagation. Absent → 0 (unknown).
        private static double RadiusOf(JsonElement body) =>
            body.TryGetProperty("radius_m", out var r) && r.ValueKind == JsonValueKind.Number
                ? r.GetDouble() : 0.0;

        private static CelestialBodyId ParseBodyId(string id)
        {
            if (string.Equals(id, "helia", StringComparison.OrdinalIgnoreCase))
                return CelestialBodyId.Root; // the star is the universe root
            if (Enum.TryParse<CelestialBodyId>(id, ignoreCase: true, out var parsed))
                return parsed;
            throw new FormatException(
                $"unknown body id '{id}' — add it to CelestialBodyId (see A7 note) ");
        }
    }
}
