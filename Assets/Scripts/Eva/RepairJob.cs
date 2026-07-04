#nullable enable annotations

using System;

namespace KSPClone.Eva
{
    /// <summary>
    /// The EVA repair workflow — a direct implementation of SPEC-COOP-03
    /// (REQ-03-020..024) and the crew-system severity gates, server-side and
    /// deterministic. One instance per attempted repair; the server owns it,
    /// clients only see replicated progress.
    ///
    /// Contract highlights, each covered by a test:
    ///  - severity gates: minor = ingénierie 1+, major = 4+, critical = 7+
    ///    (5+ for the engineer specialisation) — crew_system integration.
    ///  - REQ-03-020: the spare is consumed at COMPLETION, atomically with
    ///    the failure clearing; an interrupted repair keeps the spare and
    ///    loses the progress.
    ///  - REQ-03-023: the 'bricoleur' trait may attempt WITHOUT the spare:
    ///    40% success, failure deals +20 damage to the part, one attempt per
    ///    failure ever.
    /// </summary>
    public enum RepairSeverity : byte { Minor, Major, Critical }

    public enum RepairRefusal : byte
    {
        None, SkillTooLow, SpareMissing, AlreadyRepairing, BricoleurSpent,
    }

    public sealed class RepairJob
    {
        public readonly string FailureModeId;
        public readonly RepairSeverity Severity;
        public readonly string? RequiredSpare;      // null = no consumable needed
        public readonly double BaseRepairTimeS;

        public double Progress01 { get; private set; }
        public bool Completed { get; private set; }
        public bool IsBricoleurAttempt { get; private set; }

        private readonly KerbonautStats _stats;
        private readonly EvaSuit _suit;
        private readonly double _effectiveTimeS;

        private RepairJob(string modeId, RepairSeverity sev, string? spare, double baseTime,
                          in KerbonautStats stats, EvaSuit suit, bool bricoleur)
        {
            FailureModeId = modeId; Severity = sev; RequiredSpare = spare;
            BaseRepairTimeS = baseTime; _stats = stats; _suit = suit;
            IsBricoleurAttempt = bricoleur;
            _effectiveTimeS = baseTime * stats.RepairTimeMultiplier;
        }

        /// <summary>Severity gate from the crew system (engineer spec lowers critical to 5).</summary>
        public static int RequiredSkill(RepairSeverity sev, bool engineerSpec) => sev switch
        {
            RepairSeverity.Minor => 1,
            RepairSeverity.Major => 4,
            RepairSeverity.Critical => engineerSpec ? 5 : 7,
            _ => int.MaxValue,
        };

        /// <summary>
        /// Validates and creates a repair attempt. <paramref name="bricoleurAlreadySpent"/>
        /// is per-failure server state (REQ-03-023: one improvised attempt ever).
        /// </summary>
        public static RepairRefusal TryStart(
            string modeId, RepairSeverity severity, string? requiredSpare, double baseRepairTimeS,
            in KerbonautStats stats, EvaSuit suit, bool bricoleurAlreadySpent, out RepairJob? job)
        {
            job = null;
            if (stats.Ingenierie < RequiredSkill(severity, stats.IsEngineerSpec))
                return RepairRefusal.SkillTooLow;

            bool improvised = false;
            if (requiredSpare is not null && !suit.Has(requiredSpare))
            {
                if (!stats.HasBricoleur) return RepairRefusal.SpareMissing;
                if (bricoleurAlreadySpent) return RepairRefusal.BricoleurSpent;
                improvised = true;
            }

            job = new RepairJob(modeId, severity, requiredSpare, baseRepairTimeS, stats, suit, improvised);
            return RepairRefusal.None;
        }

        /// <summary>Advance the timer. Returns true while still running.</summary>
        public bool Tick(double dt)
        {
            if (Completed) return false;
            Progress01 = Math.Min(1.0, Progress01 + dt / Math.Max(_effectiveTimeS, 1e-6));
            return Progress01 < 1.0;
        }

        /// <summary>REQ-03-020: interruption loses progress, KEEPS the spare.</summary>
        public void Interrupt() => Progress01 = 0.0;

        public readonly struct Outcome
        {
            public readonly bool Success;
            public readonly bool SpareConsumed;
            public readonly double DamageToPart;   // bricoleur failure: +20 HP damage
            public Outcome(bool success, bool spareConsumed, double damage)
            { Success = success; SpareConsumed = spareConsumed; DamageToPart = damage; }
        }

        /// <summary>
        /// Called by the server when Progress01 reaches 1. Atomic by
        /// construction: the spare leaves the suit in the same call that
        /// reports success — there is no state where the spare is gone and
        /// the failure still active (REQ-03-020 / MULTI-consistency note).
        /// <paramref name="roll01"/> comes from the server's deterministic
        /// per-failure RNG stream.
        /// </summary>
        public Outcome Complete(double roll01)
        {
            if (Completed) throw new InvalidOperationException("already completed");
            if (Progress01 < 1.0) throw new InvalidOperationException("repair not finished");
            Completed = true;

            if (IsBricoleurAttempt)
            {
                bool ok = roll01 < 0.40;                        // REQ-03-023
                return new Outcome(ok, spareConsumed: false, damage: ok ? 0 : 20.0);
            }

            bool consumed = false;
            if (RequiredSpare is not null)
            {
                consumed = _suit.Drop(RequiredSpare);
                if (!consumed) // spare vanished mid-repair (dropped/transferred): repair fails, nothing consumed
                    return new Outcome(false, false, 0);
            }
            return new Outcome(true, consumed, 0);
        }
    }
}
