#nullable enable annotations

using System;
using NUnit.Framework;
using KSPClone.Eva;

namespace KSPClone.Eva.Tests
{
    /// <summary>
    /// SPEC-COOP-05 welding gesture. A PD "bot" stands in for the player:
    /// full gain plays like an expert, low gain like a human hand. Mirrors
    /// the .NET 8 harness. Tuning constants equal the validated prototype.
    /// </summary>
    public sealed class WeldingGestureTests
    {
        private static readonly KerbonautStats Avg = new(5, 5, 5);
        private const double Dt = 1.0 / 60;

        private static double BotPlay(WeldingGesture g, EvaSuit suit, double maxT, bool isolate, double gain = 0.10)
        {
            g.SectionIsolated = isolate;
            double t = 0;
            while (!g.Done && t < maxT)
            {
                var (rx, ry) = g.ReticlePosition;
                var (cx, cy) = g.CrackPoint(g.CrackFront01);
                suit.Monoprop -= g.Step(Math.Clamp((cx - rx) * gain, -1, 1),
                                        Math.Clamp((cy - ry) * gain, -1, 1), Dt);
                t += Dt;
            }
            return g.Quality01;
        }

        [Test]
        public void SameSeedSameInputs_ReplayIdentically()
        {
            var g1 = new WeldingGesture(Avg, 42);
            var g2 = new WeldingGesture(Avg, 42);
            for (int i = 0; i < 600; i++) { g1.Step(0.3, -0.2, Dt); g2.Step(0.3, -0.2, Dt); }
            Assert.AreEqual(g1.ReticlePosition, g2.ReticlePosition, "REQ-05-006 determinism");
            Assert.AreEqual(g1.CrackFront01, g2.CrackFront01);
        }

        [Test]
        public void ExpertPlay_WithIsolatedSection_ReachesParfait()
        {
            var g = new WeldingGesture(Avg, 7);
            double q = BotPlay(g, new EvaSuit(), 120, isolate: true);
            Assert.IsTrue(g.Done);
            Assert.AreEqual(RepairQuality.Parfait, WeldingGesture.Tier(q));
        }

        [Test]
        public void JetAndStress_DegradeAHumanHand()
        {
            var calm = new WeldingGesture(Avg, 7);
            double qIso = BotPlay(calm, new EvaSuit(), 240, isolate: true, gain: 0.035);
            var hard = new WeldingGesture(new KerbonautStats(5, 3, 5, stress: 0.9), 7);
            double qJet = BotPlay(hard, new EvaSuit(), 240, isolate: false, gain: 0.035);
            Assert.IsTrue(hard.Done, "REQ-05-002: always finishes");
            Assert.IsTrue(qJet < qIso || hard.ElapsedS > calm.ElapsedS * 1.15,
                "the coop hook must change the outcome for imperfect control");
        }

        [Test]
        public void IdlePlayer_StillCompletes_WithinTwiceBase_AsBacle()
        {
            var suit = new EvaSuit(); suit.Carry("kit_etancheite");
            RepairJob.TryStart("fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, Avg, suit, false, out var job);
            var session = new WeldingRepairSession(job!, new WeldingGesture(Avg, 99));
            double t = 0, baseEff = 45 * Avg.RepairTimeMultiplier;
            while (session.Tick(0, 0, Dt, suit)) t += Dt;
            Assert.GreaterOrEqual(job!.Progress01, 1.0, "REQ-05-002: failure impossible");
            Assert.LessOrEqual(t, baseEff * 2 * 1.02, "2x upper bound");
            Assert.AreEqual(RepairQuality.Bacle, session.FinalTier);
            Assert.AreEqual(0.05, session.WearPenalty, "REQ-05-003 bâclé wear");
        }

        [Test]
        public void GoodGesture_FinishesEarly_ParfaitRefundsDurability()
        {
            var suit = new EvaSuit(); suit.Carry("kit_etancheite");
            RepairJob.TryStart("fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, Avg, suit, false, out var job);
            var g = new WeldingGesture(Avg, 7) { SectionIsolated = true };
            var session = new WeldingRepairSession(job!, g);
            double t = 0;
            while (session.Tick(
                Math.Clamp((g.CrackPoint(g.CrackFront01).x - g.ReticlePosition.x) * 0.10, -1, 1),
                Math.Clamp((g.CrackPoint(g.CrackFront01).y - g.ReticlePosition.y) * 0.10, -1, 1), Dt, suit)) t += Dt;

            Assert.Less(t, 45 * Avg.RepairTimeMultiplier, "gesture completion beats the timer");
            Assert.IsTrue(job!.Complete(0.99).Success);
            Assert.AreEqual(WeldingGesture.ParfaitDurabilityRefund, session.DurabilityRefund);
        }

        [Test]
        public void GestureNudges_ConsumeMonoprop_ScaledByFitness()
        {
            var s5 = new EvaSuit(); BotPlay(new WeldingGesture(Avg, 5), s5, 120, true);
            var s10 = new EvaSuit(); BotPlay(new WeldingGesture(new KerbonautStats(5, 10, 5), 5), s10, 120, true);
            double u5 = EvaSuit.MonopropCapacity - s5.Monoprop;
            double u10 = EvaSuit.MonopropCapacity - s10.Monoprop;
            Assert.Greater(u5, 0);
            Assert.Less(u10, u5, "condition physique scales gesture monoprop");
        }
    }
}
