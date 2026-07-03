namespace KSPClone.SimCore
{
    /// <summary>
    /// Stable ids for celestial bodies. 0-3 are the original demo ids (kept
    /// so WorldSeed and older fixtures keep compiling); 10+ are the Hélia
    /// system bodies, matching content/config/star_system_v1.1.json ids by
    /// name (StarSystemLoader parses them case-insensitively). Append-only:
    /// values are persisted, never renumber.
    /// </summary>
    public enum CelestialBodyId
    {
        Root = 0,
        Planet = 1,
        Moon = 2,
        Sun = 3,

        // Hélia system (content v1.1)
        Braise = 10,
        Sirene = 11,
        Verdane = 12,
        Meline = 13,
        Croc = 14,
        Ocre = 15,
        Silex = 16,
        Goliath = 17,
        Vulcain = 18,
        Glacia = 19,
        Cendre = 20,
        Ondine = 21,
        Errante = 22,
        Frimas = 23,
    }
}
