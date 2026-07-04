#nullable enable annotations

using System;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Terrain;
using KSPClone.Eva;

namespace KSPClone.Eva.Tests
{
    /// <summary>
    /// EVA core against the crew-system formulas and SPEC-COOP-03 contracts.
    /// Mirrors the .NET 8 verification harness (12 checks, all green there).
    /// </summary>
    public sealed class EvaTests
    {
        private static readonly KerbonautStats Avg = new(5, 5, 5);

        [Test]
        public void Jetpack_IntegratedDv_MatchesNominalBudget()
        {
            var suit = new EvaSuit();
            var vel = Vector3d.Zero;
            while (suit.Monoprop > 0)
            {
                var (nv, used) = Jetpack.Step(vel, new Vector3d(1, 0, 0), Avg, 0, 0.1);
                if (used > suit.Monoprop) break;
                suit.Monoprop -= used; vel = nv;
            }
            double budget = Jetpack.DvBudget(Avg, 0);
            Assert.AreEqual(500.0, budget, 1.0, "nominal budget at stats 5, empty-handed");
            Assert.AreEqual(budget, vel.Length, budget * 0.01, "integration matches the closed form");
        }

        [Test]
        public void Jetpack_SparesAndFitness_ScaleTheBudget()
        {
            Assert.Less(Jetpack.DvBudget(Avg, 2), Jetpack.DvBudget(Avg, 0), "+15%/spare (REQ-03-021)");
            Assert.Greater(Jetpack.DvBudget(new KerbonautStats(5, 10, 5), 0), Jetpack.DvBudget(Avg, 0));
        }

        [Test]
        public void Walking_StaysGluedToMelineTerrain()
        {
            var meline = new TerrainParams(1.9e5, 6300, 0.7, 1111);
            var dir = new Vector3d(0.4, 0.2, 0.89).Normalized();
            double ground = meline.RadiusM + TerrainCollision.QueryAltitude(meline, dir);
            var st = new SurfaceLocomotion.State(dir * ground, Vector3d.Zero, true);
            for (int i = 0; i < 2000; i++)
            {
                st = SurfaceLocomotion.Walk(meline, st, new Vector3d(0, 1, 0), Avg, 0.05);
                double alt = TerrainCollision.AltitudeAboveGround(meline, st.Position);
                Assert.Less(Math.Abs(alt), 0.3, $"detached from ground at step {i}");
            }
        }

        [Test]
        public void Jump_OnCroc_ReachesBallisticApex()
        {
            var croc = new TerrainParams(6.5e4, 5100, 0.9, 2222);
            const double crocMu = 1.9e9;
            var dir = new Vector3d(0.1, 0.95, 0.3).Normalized();
            double ground = croc.RadiusM + TerrainCollision.QueryAltitude(croc, dir);
            var st = new SurfaceLocomotion.State(dir * ground, Vector3d.Zero, true);
            st = SurfaceLocomotion.Jump(st, Avg);

            double g = SurfaceLocomotion.SurfaceGravity(crocMu, st.Position);
            double v = SurfaceLocomotion.BaseJumpSpeed * Avg.MoveSpeedMultiplier;
            double expected = v * v / (2 * g);

            double apex = 0, start = st.Position.Length;
            for (int i = 0; i < 20000 && !st.Grounded; i++)
            {
                st = SurfaceLocomotion.Ballistic(croc, st, crocMu, 0.02);
                apex = Math.Max(apex, st.Position.Length - start);
            }
            Assert.IsTrue(st.Grounded, "must land");
            Assert.AreEqual(expected, apex, expected * 0.02);
        }

        [Test]
        public void Repair_SeverityGates_FollowTheCrewSystem()
        {
            var suit = new EvaSuit(); suit.Carry("module_turbopompe");
            Assert.AreEqual(RepairRefusal.SkillTooLow, RepairJob.TryStart(
                "engine_shutdown", RepairSeverity.Critical, "module_turbopompe", 120,
                new KerbonautStats(6, 5, 5), suit, false, out _));
            Assert.AreEqual(RepairRefusal.None, RepairJob.TryStart(
                "engine_shutdown", RepairSeverity.Critical, "module_turbopompe", 120,
                new KerbonautStats(7, 5, 5), suit, false, out _));
            Assert.AreEqual(RepairRefusal.None, RepairJob.TryStart(
                "engine_shutdown", RepairSeverity.Critical, "module_turbopompe", 120,
                new KerbonautStats(5, 5, 5, isEngineerSpec: true), suit, false, out _),
                "engineer specialisation lowers the critical gate to 5");
        }

        [Test]
        public void Repair_InterruptKeepsSpare_CompletionConsumesAtomically()
        {
            var suit = new EvaSuit(); suit.Carry("kit_etancheite");
            RepairJob.TryStart("fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, Avg, suit, false, out var job);
            double effective = 45 * Avg.RepairTimeMultiplier;
            for (double t = 0; t < effective * 0.8; t += 0.5) job!.Tick(0.5);
            job!.Interrupt();
            Assert.IsTrue(suit.Has("kit_etancheite"), "REQ-03-020: interruption keeps the spare");
            Assert.AreEqual(0.0, job.Progress01, "progress is lost");

            while (job.Tick(0.5)) { }
            var outcome = job.Complete(0.99);
            Assert.IsTrue(outcome.Success && outcome.SpareConsumed);
            Assert.IsFalse(suit.Has("kit_etancheite"), "REQ-03-020: consumed atomically with success");
        }

        [Test]
        public void Repair_BricoleurContract()
        {
            var empty = new EvaSuit();
            var bric = new KerbonautStats(5, 5, 5, hasBricoleur: true);
            Assert.AreEqual(RepairRefusal.SpareMissing, RepairJob.TryStart(
                "fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, Avg, empty, false, out _));

            RepairJob.TryStart("fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, bric, empty, false, out var job);
            while (job!.Tick(0.5)) { }
            var fail = job.Complete(0.7);
            Assert.IsFalse(fail.Success);
            Assert.AreEqual(20.0, fail.DamageToPart, "REQ-03-023: failed improvisation damages the part");

            Assert.AreEqual(RepairRefusal.BricoleurSpent, RepairJob.TryStart(
                "fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, bric, empty, true, out _),
                "one improvised attempt per failure, ever");

            RepairJob.TryStart("fuel_leak", RepairSeverity.Major, "kit_etancheite", 45, bric, empty, false, out var job2);
            while (job2!.Tick(0.5)) { }
            Assert.IsTrue(job2.Complete(0.39).Success, "40% success threshold");
        }

        [Test]
        public void Stress_Above80Percent_SlowsRepairsByHalf()
        {
            var calm = new KerbonautStats(5, 5, 5, stress: 0.5);
            var panic = new KerbonautStats(5, 5, 5, stress: 0.9);
            Assert.AreEqual(1.5, panic.RepairTimeMultiplier / calm.RepairTimeMultiplier, 1e-9);
        }

        [Test]
        public void TransferRanges_MatchTheSpec()
        {
            Assert.IsTrue(TransferRules.CanReachKerbonaut(Vector3d.Zero, new Vector3d(1.9, 0, 0)));
            Assert.IsFalse(TransferRules.CanReachKerbonaut(Vector3d.Zero, new Vector3d(2.1, 0, 0)));
            Assert.IsTrue(TransferRules.CanReachContainer(Vector3d.Zero, new Vector3d(0, 2.9, 0)));
            Assert.IsFalse(TransferRules.CanReachContainer(Vector3d.Zero, new Vector3d(0, 3.1, 0)));
        }
    }
}
