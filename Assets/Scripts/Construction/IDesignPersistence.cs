#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.Construction
{
    /// <summary>
    /// Durability seam for Designs (M3-T05, BUILD-1/2, ADR-0007). Construction and
    /// Net stay engine- and DB-agnostic (asmdef boundary, ADR-0020): the concrete
    /// Postgres store (<c>KSPClone.Persistence.DesignStore</c>) implements this and
    /// is injected by the Server layer, the only assembly that references Npgsql.
    /// A null implementation means "run in-memory, persistence disabled".
    /// </summary>
    public interface IDesignPersistence
    {
        /// <summary>Write-through the whole Design (folded tree + seq) after an accepted edit.</summary>
        void Save(Design design);

        /// <summary>Rehydrate every persisted Design on startup (empty if none / DB fresh).</summary>
        IReadOnlyList<Design> LoadAll();
    }
}
