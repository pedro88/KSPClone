#nullable enable annotations

using System;
using System.IO;
using NUnit.Framework;
using KSPClone.Construction;

namespace KSPClone.Construction.Tests
{
    /// <summary>
    /// PartCatalogLoader + PartMeshBuilder against the real content file
    /// (content/config/rocket_parts_v1.3.json, v1.3.1+). Locks the unit
    /// conversions at the content boundary and guarantees every part builds
    /// a sane preview mesh.
    /// </summary>
    public sealed class PartCatalogLoaderTests
    {
        private static string FindContentFile()
        {
            var rel = Path.Combine("content", "config", "rocket_parts_v1.3.json");
            var dir = Directory.GetCurrentDirectory();
            for (int i = 0; i < 6 && dir != null; i++, dir = Path.GetDirectoryName(dir))
            {
                var candidate = Path.Combine(dir, rel);
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException(rel);
        }

        private static PartCatalogLoader.Result Load()
            => PartCatalogLoader.LoadFromJson(File.ReadAllText(FindContentFile()));

        [Test]
        public void Loads_All43Parts()
        {
            Assert.AreEqual(43, Load().LoadedParts.Count);
        }

        [Test]
        public void UnitConversions_HoldAtTheContentBoundary()
        {
            var cat = Load().Catalog;
            Assert.IsTrue(cat.TryGet(new PartTypeId("pod_mk1"), out var pod));
            Assert.AreEqual(840.0, pod.DryMassKg, 1e-9, "tonnes -> kg");

            Assert.IsTrue(cat.TryGet(new PartTypeId("engine_swivel"), out var swivel));
            Assert.AreEqual(215_000.0, swivel.EngineThrustN, 1e-6, "kN -> N (vacuum)");
            Assert.AreEqual(320.0, swivel.EngineIspS, 1e-9);

            Assert.IsTrue(cat.TryGet(new PartTypeId("tank_s"), out var tank));
            Assert.AreEqual(400 * 5.0, tank.PropellantKg, 1e-9, "fuel units -> kg (1u = 5kg)");
            Assert.IsFalse(tank.IsEngine);
        }

        [Test]
        public void Srb_IsEngineWithBuiltInPropellant()
        {
            var cat = Load().Catalog;
            Assert.IsTrue(cat.TryGet(new PartTypeId("srb_hammer"), out var srb));
            Assert.IsTrue(srb.IsEngine);
            Assert.AreEqual(375 * 5.0, srb.PropellantKg, 1e-9);
            Assert.IsFalse(srb.IsStageSeparator);
        }

        [Test]
        public void Decouplers_AreStageSeparators_RadialIncluded()
        {
            var cat = Load().Catalog;
            foreach (var id in new[] { "decoupler_s", "decoupler_m", "decoupler_radial" })
            {
                Assert.IsTrue(cat.TryGet(new PartTypeId(id), out var d));
                Assert.IsTrue(d.IsStageSeparator, id);
            }
            Assert.IsTrue(cat.TryGet(new PartTypeId("adapter_m_s"), out var adapter));
            Assert.IsFalse(adapter.IsStageSeparator, "adapters do not stage");
        }

        [Test]
        public void CostAndCrashTolerance_FlowIntoPartType()
        {
            var cat = Load().Catalog;
            Assert.IsTrue(cat.TryGet(new PartTypeId("engine_mainsail"), out var mainsail));
            Assert.AreEqual(13_000.0, mainsail.CostFunds, 1e-9);
            Assert.AreEqual(7.0, mainsail.CrashToleranceMs, 1e-9);
        }

        [Test]
        public void AttachNodes_MapToVabSockets()
        {
            var cat = Load().Catalog;
            Assert.IsTrue(cat.TryGet(new PartTypeId("tank_s"), out var tank));
            Assert.IsTrue(tank.HasAttachPoint("top"));
            Assert.IsTrue(tank.HasAttachPoint("bottom"));
            Assert.IsTrue(cat.TryGet(new PartTypeId("battery_s"), out var bat));
            Assert.IsTrue(bat.HasAttachPoint("radial-1"));
        }

        [Test]
        public void EveryPart_BuildsASaneMesh()
        {
            var r = Load();
            foreach (var id in r.LoadedParts)
            {
                Assert.IsTrue(r.Catalog.TryGet(id, out var type));
                var mesh = PartMeshBuilder.Build(type);

                Assert.Greater(mesh.VertexCount, 3, $"{id}: vertices");
                Assert.AreEqual(0, mesh.Triangles.Length % 3, $"{id}: triangle indices");
                Assert.Greater(mesh.Triangles.Length, 0, $"{id}: has faces");

                float minY = float.MaxValue, maxY = float.MinValue, maxR = 0f;
                for (int i = 0; i < mesh.VertexCount; i++)
                {
                    float x = mesh.Vertices[i*3], y = mesh.Vertices[i*3+1], z = mesh.Vertices[i*3+2];
                    Assert.IsFalse(float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z), $"{id}: NaN vertex");
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                    maxR = Math.Max(maxR, (float)Math.Sqrt(x*x + z*z));
                }
                foreach (var t in mesh.Triangles)
                    Assert.IsTrue(t >= 0 && t < mesh.VertexCount, $"{id}: index out of range");

                // Mesh must honour the content geometry envelope (±5% + flanges).
                Assert.AreEqual(type.HeightM, maxY - minY, type.HeightM * 0.05 + 1e-6, $"{id}: height");
                Assert.LessOrEqual(maxR, type.RadiusM * 1.10 + 1e-6, $"{id}: radius envelope");
            }
        }

        [Test]
        public void DesignStats_SumCost_OverATwoPartStack()
        {
            var r = Load();
            var root = new PartNode(new NodeId(1), new PartTypeId("pod_mk1"), default, "", default);
            var tree = new PartTree(root);
            tree.Add(new PartNode(new NodeId(2), new PartTypeId("tank_s"), root.Id, "bottom", default));
            var stats = DesignStats.Compute(tree, r.Catalog);
            Assert.AreEqual(2, stats.PartCount);
            Assert.AreEqual(600.0 + 500.0, stats.TotalCostFunds, 1e-9);
        }
    }
}
