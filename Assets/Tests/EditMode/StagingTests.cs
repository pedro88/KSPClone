using System;
using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Construction;
using KSPClone.Launch;

namespace KSPClone.SimCore.Tests
{
    /// <summary>
    /// Staging (PHYS-8): the plan derived at launch, the split mechanics
    /// (mass + engine partition + momentum-conserving separation), and the
    /// Engineer-authority gate.
    /// </summary>
    [TestFixture]
    public sealed class StagingTests
    {
        private static readonly Orbit Pad =
            new Orbit(7_000_000.0, 0.0, 0, 0, 0, 0, 0, CelestialBodyId.Planet);

        // --- test catalog ---------------------------------------------------

        private static PartType Pod() => new(new PartTypeId("pod"), 500.0, category: "command");
        private static PartType Dec() => new(new PartTypeId("decoupler_s"), 40.0, category: "structural", isStageSeparator: true);
        private static PartType Tank() => new(new PartTypeId("tank"), 100.0, propellantKg: 900.0, category: "fuel_tank");
        private static PartType Eng() => new(new PartTypeId("engine"), 300.0, engineThrustN: 200_000.0, engineIspS: 250.0, category: "engine");

        private static PartCatalog Catalog() => new(new[] { Pod(), Dec(), Tank(), Eng() });

        // pod(1) → dec1(2) → tank1(3) → eng1(4) → dec2(5) → tank2(6) → eng2(7)
        // stage 0: pod ; stage 1: dec1,tank1,eng1 ; stage 2: dec2,tank2,eng2
        private static PartTree TwoStageTree()
        {
            var tree = new PartTree(new PartNode(new NodeId(1), new PartTypeId("pod"), NodeId.None, "", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(2), new PartTypeId("decoupler_s"), new NodeId(1), "bottom", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(3), new PartTypeId("tank"),        new NodeId(2), "bottom", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(4), new PartTypeId("engine"),      new NodeId(3), "bottom", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(5), new PartTypeId("decoupler_s"), new NodeId(4), "bottom", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(6), new PartTypeId("tank"),        new NodeId(5), "bottom", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(7), new PartTypeId("engine"),      new NodeId(6), "bottom", PartPose.Identity));
            return tree;
        }

        // --- plan builder ---------------------------------------------------

        [Test]
        public void PlanBuilder_TwoStages_FiresBottomStageFirst()
        {
            var tree = TwoStageTree();
            var eng4 = new EngineModule("e4", 1, 1, Vector3d.Zero, new Vector3d(0, 1, 0), 0);
            var eng7 = new EngineModule("e7", 1, 1, Vector3d.Zero, new Vector3d(0, 1, 0), 0);
            EngineModule ForNode(NodeId n) => n.Value == 4 ? eng4 : n.Value == 7 ? eng7 : null;

            var plan = StagingPlanBuilder.Build(tree, Catalog(), ForNode);

            Assert.AreEqual(2, plan.Steps.Count);
            // Each stage = decoupler(40) + tank(100+900) + engine(300) = 1340.
            Assert.AreEqual(1340.0, plan.Steps[0].JettisonMassKg, 1e-6);
            Assert.AreEqual(1340.0, plan.Steps[1].JettisonMassKg, 1e-6);
            // Bottom stage (stage 2, node 7's engine) fires first.
            Assert.AreSame(eng7, plan.Steps[0].Engines.Single());
            Assert.AreSame(eng4, plan.Steps[1].Engines.Single());
        }

        [Test]
        public void PlanBuilder_NoDecouplers_IsEmpty()
        {
            var tree = new PartTree(new PartNode(new NodeId(1), new PartTypeId("pod"), NodeId.None, "", PartPose.Identity));
            tree.Add(new PartNode(new NodeId(2), new PartTypeId("tank"), new NodeId(1), "bottom", PartPose.Identity));
            var plan = StagingPlanBuilder.Build(tree, Catalog(), _ => null);
            Assert.AreEqual(0, plan.Steps.Count);
        }

        // --- split mechanics ------------------------------------------------

        private static (SimWorld world, Vessel v, BubbleRegistry reg, VesselMassRegistry masses,
                        VesselEngineRegistry engines, VesselStagingRegistry plans, EngineModule engA, EngineModule engB)
            SetupTwoStageVessel(Vector3d baseVel)
        {
            var world = new SimWorld();
            var v = new Vessel(VesselId.New(), Pad)
            {
                State = VesselState.ActivePhysics,
                CachedWorldPosition = Vector3d.Zero,
                CachedWorldVelocity = baseVel,
                CachedOrientation = Quaterniond.Identity, // +Y stack axis
            };
            world.RegisterVessel(v);

            var reg = new BubbleRegistry();
            var bubble = reg.Create(Vector3d.Zero);
            bubble.Add(v.Id); v.BubbleId = bubble.Id;

            var masses = new VesselMassRegistry();
            masses.Set(v.Id, new RigidVesselMass(3180.0, 3180.0, 3180.0, 3180.0));

            var engA = new EngineModule("upper", 1, 1, Vector3d.Zero, new Vector3d(0, 1, 0), 100); // stage 1
            var engB = new EngineModule("lower", 1, 1, Vector3d.Zero, new Vector3d(0, 1, 0), 100); // stage 2 (bottom)
            var engines = new VesselEngineRegistry();
            engines.Set(v.Id, new[] { engA, engB });

            var plans = new VesselStagingRegistry();
            plans.Set(v.Id, new StagingPlan(new[]
            {
                new StageStep(1340.0, new[] { engB }), // bottom first
                new StageStep(1340.0, new[] { engA }),
            }));
            return (world, v, reg, masses, engines, plans, engA, engB);
        }

        [Test]
        public void FireStage_SplitsVessel_ConservesMomentum_AndSeparates()
        {
            var s = SetupTwoStageVessel(new Vector3d(0, 100, 0));
            var ctrl = new StagingController(s.world, s.reg, s.masses, s.engines, s.plans);

            Assert.IsTrue(ctrl.FireStage(s.v.Id));
            Assert.AreEqual(2, s.world.Vessels.Count, "a new vessel carries the spent stage");
            Assert.AreEqual(1, s.v.StageIndex);

            var jettId = s.world.Vessels.Keys.Single(id => !id.Equals(s.v.Id));
            var jett = s.world.Vessels[jettId];

            // Masses split.
            Assert.AreEqual(1840.0, s.masses.Get(s.v.Id).MassKg, 1e-6);
            Assert.AreEqual(1340.0, s.masses.Get(jettId).MassKg, 1e-6);

            // Linear momentum conserved (baseVel · totalMass).
            double pRemain = s.v.CachedWorldVelocity.Value.Y * 1840.0;
            double pJett = jett.CachedWorldVelocity.Value.Y * 1340.0;
            Assert.AreEqual(100.0 * 3180.0, pRemain + pJett, 1e-3);

            // They actually separate: upper pushed +Y, spent stage −Y, at ~2.5 m/s relative.
            double relSpeed = s.v.CachedWorldVelocity.Value.Y - jett.CachedWorldVelocity.Value.Y;
            Assert.AreEqual(StagingController.SeparationSpeedMps, relSpeed, 1e-6);
            Assert.Greater(s.v.CachedWorldVelocity.Value.Y, 100.0);
            Assert.Less(jett.CachedWorldVelocity.Value.Y, 100.0);

            // Engines partition: the bottom engine leaves, the upper stays.
            Assert.AreSame(s.engA, s.engines.EnginesFor(s.v.Id).Single());
            Assert.AreSame(s.engB, s.engines.EnginesFor(jettId).Single());

            // Both share the bubble.
            Assert.AreEqual(s.v.BubbleId, jett.BubbleId);
        }

        [Test]
        public void FireStage_Sequence_ThenExhausted()
        {
            var s = SetupTwoStageVessel(new Vector3d(0, 100, 0));
            var ctrl = new StagingController(s.world, s.reg, s.masses, s.engines, s.plans);

            Assert.IsTrue(ctrl.FireStage(s.v.Id));  // drop stage 2
            Assert.IsTrue(ctrl.FireStage(s.v.Id));  // drop stage 1
            Assert.AreEqual(3, s.world.Vessels.Count);
            Assert.AreEqual(2, s.v.StageIndex);
            // Only the pod remains.
            Assert.AreEqual(500.0, s.masses.Get(s.v.Id).MassKg, 1e-6);

            Assert.IsFalse(ctrl.FireStage(s.v.Id), "no stages left to fire");
        }

        [Test]
        public void FireStage_NoPlan_ReturnsFalse()
        {
            var s = SetupTwoStageVessel(Vector3d.Zero);
            var plans = new VesselStagingRegistry(); // empty
            var ctrl = new StagingController(s.world, s.reg, s.masses, s.engines, plans);
            Assert.IsFalse(ctrl.FireStage(s.v.Id));
        }

        // --- authority ------------------------------------------------------

        [Test]
        public void RequestStage_Authority_EngineerOrVacantConsoleFallback()
        {
            var world = new SimWorld(WorldSeed.CreateBodies());
            var sim = new ServerSimulation(world);
            var v = new Vessel(VesselId.New(), Pad) { State = VesselState.ActivePhysics };
            world.RegisterVessel(v);

            var pilot = new PlayerId(Guid.NewGuid());
            var engineer = new PlayerId(Guid.NewGuid());

            // No seat at all → refused.
            Assert.IsFalse(sim.RequestStage(pilot, v.Id));

            // Pilot seated, Engineer vacant → present crew may stage (fallback).
            sim.Controls.Occupy(pilot, v.Id, Station.Pilot);
            Assert.IsTrue(sim.RequestStage(pilot, v.Id));

            // A human takes Engineer → only they may; the pilot is now refused.
            sim.Controls.Occupy(engineer, v.Id, Station.Engineer);
            Assert.IsFalse(sim.RequestStage(pilot, v.Id));
            Assert.IsTrue(sim.RequestStage(engineer, v.Id));
        }
    }
}
