#nullable enable annotations

using System;

namespace KSPClone.Construction
{
    /// <summary>
    /// A small stock part library modelled on KSP's early parts (mass/thrust/Isp
    /// rounded to plausible values). Enough to assemble a flyable rocket in the
    /// VAB and launch it. Not a balance pass — reference data for the demo. Masses
    /// in kg, thrust in N, Isp in s.
    /// </summary>
    public static class StockParts
    {
        public static readonly PartTypeId Mk1Pod        = new("mk1-command-pod");
        public static readonly PartTypeId FlT400        = new("fl-t400-tank");
        public static readonly PartTypeId FlT800        = new("fl-t800-tank");
        public static readonly PartTypeId Swivel        = new("lv-t45-swivel");
        public static readonly PartTypeId Terrier       = new("lv-909-terrier");
        public static readonly PartTypeId Decoupler     = new("tr-18a-decoupler");
        public static readonly PartTypeId NoseCone      = new("aerodynamic-nose-cone");

        /// <summary>Well-known id of the shared demo Design every client joins (like WorldSeed.SeedVesselId).</summary>
        public static readonly DesignId DemoDesignId = new(new Guid("00000000-0000-0000-0000-0000000000d3"));

        /// <summary>The shared demo Design, seeded with a Mk1 pod as its root.</summary>
        public static Design CreateDemoDesign() => Design.Create(DemoDesignId, "Demo Rocket", Mk1Pod);

        private static AttachPoint Ap(string key, double y) => new(key, new PartPose(0, y, 0, 0, 0, 0, 1));

        /// <summary>
        /// The default stock catalog used by the demo VAB. Attach-point offsets are
        /// ±half-height so parts stack flush (used by PartLayout + presentation).
        /// </summary>
        public static PartCatalog Catalog() => new(new[]
        {
            new PartType(Mk1Pod, dryMassKg: 840, displayName: "Mk1 Command Pod",
                heightM: 1.1, radiusM: 0.625, category: "command",
                attachPoints: new[] { Ap("bottom", -0.55), Ap("top", 0.55) }),

            new PartType(FlT400, dryMassKg: 250, propellantKg: 2000, displayName: "FL-T400 Fuel Tank",
                heightM: 1.9, radiusM: 0.625, category: "fuel_tank",
                attachPoints: new[] { Ap("top", 0.95), Ap("bottom", -0.95) }),

            new PartType(FlT800, dryMassKg: 500, propellantKg: 4000, displayName: "FL-T800 Fuel Tank",
                heightM: 3.75, radiusM: 0.625, category: "fuel_tank",
                attachPoints: new[] { Ap("top", 1.875), Ap("bottom", -1.875) }),

            new PartType(Swivel, dryMassKg: 1500, engineThrustN: 215_000, engineIspS: 320,
                displayName: "LV-T45 'Swivel' Engine", heightM: 1.5, radiusM: 0.625, category: "engine",
                attachPoints: new[] { Ap("top", 0.75) }),

            new PartType(Terrier, dryMassKg: 500, engineThrustN: 60_000, engineIspS: 345,
                displayName: "LV-909 'Terrier' Engine", heightM: 0.8, radiusM: 0.55, category: "engine",
                attachPoints: new[] { Ap("top", 0.4) }),

            new PartType(Decoupler, dryMassKg: 50, displayName: "TR-18A Stack Decoupler",
                heightM: 0.3, radiusM: 0.625, category: "structural", isStageSeparator: true,
                attachPoints: new[] { Ap("top", 0.15), Ap("bottom", -0.15) }),

            new PartType(NoseCone, dryMassKg: 30, displayName: "Aerodynamic Nose Cone",
                heightM: 1.0, radiusM: 0.625, category: "aero",
                attachPoints: new[] { Ap("bottom", -0.5) }),
        });
    }
}
