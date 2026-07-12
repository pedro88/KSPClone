#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// Ground-control assignment (M4-T12, COMMS-6, ADR-0022): opt-in claim/
    /// release, multiple assignees allowed, nobody required. Authoritative
    /// server state (replicated so all players see who is assigned). Bonuses are
    /// active while ≥1 player is assigned and revert to baseline when none are;
    /// disconnect auto-releases (mirrors CREW-5 — no reserved post). Grants
    /// bonuses only, never physics authority (M4-T10).
    /// </summary>
    public sealed class GroundControlAssignment
    {
        private readonly HashSet<PlayerId> _assigned = new();

        public bool Claim(PlayerId player) => _assigned.Add(player);
        public bool Release(PlayerId player) => _assigned.Remove(player);
        public bool IsAssigned(PlayerId player) => _assigned.Contains(player);
        public int AssigneeCount => _assigned.Count;
        public bool AnyAssigned => _assigned.Count > 0;
        public IReadOnlyCollection<PlayerId> Assignees => _assigned;
    }
}
