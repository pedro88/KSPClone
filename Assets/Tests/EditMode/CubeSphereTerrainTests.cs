#nullable enable annotations

using System;
using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Terrain;

namespace KSPClone.Terrain.Tests
{
    /// <summary>
    /// Cubesphere LOD terrain: determinism (same seed = bitwise-identical
    /// patches on every client, no vertex replication needed), edge
    /// continuity between same-depth neighbours, altitude bounds with the
    /// ocean clamp, LOD selection behaviour, and float-precision headroom of
    /// patch-relative vertices. Mirrors the .NET 8 verification harness.
    /// </summary>
    public sealed class CubeSphereTerrainTests
    {
        // Verdane: r = 600 km, max alt 6100 m, roughness 0.5, ocean at 0.
        private static readonly TerrainParams Verdane =
            new(6.0e5, 6100, 0.5, seed: 1074, hasOcean: true, oceanLevelM: 0);

        [Test]
        public void MaxDepth_ReachesMetricResolution()
        {
            int maxDepth = LodSelector.MaxDepthFor(Verdane);
            double edge = Math.PI / 2 * Verdane.RadiusM / (1 << maxDepth) / (PatchMeshBuilder.GridSize - 1);
            Assert.LessOrEqual(edge, 4.0, "ground-level cell edge");
            Assert.Less(maxDepth, 20);
        }

        [Test]
        public void Build_IsBitwiseDeterministic()
        {
            var id = new PatchId(0, 6, 13, 27);
            var a = PatchMeshBuilder.Build(Verdane, id);
            var b = PatchMeshBuilder.Build(Verdane, id);
            Assert.IsTrue(a.Vertices.SequenceEqual(b.Vertices));
            Assert.IsTrue(a.Triangles.SequenceEqual(b.Triangles));
        }

        [Test]
        public void NeighbourPatches_ShareTheirEdge()
        {
            var left = PatchMeshBuilder.Build(Verdane, new PatchId(0, 6, 13, 27));
            var right = PatchMeshBuilder.Build(Verdane, new PatchId(0, 6, 14, 27));
            int n = PatchMeshBuilder.GridSize;
            double maxGap = 0;
            for (int j = 0; j < n; j++)
            {
                int ir = (j * n + (n - 1)) * 3, il = (j * n + 0) * 3;
                var wr = new Vector3d(left.Vertices[ir], left.Vertices[ir+1], left.Vertices[ir+2]) + left.Center;
                var wl = new Vector3d(right.Vertices[il], right.Vertices[il+1], right.Vertices[il+2]) + right.Center;
                maxGap = Math.Max(maxGap, (wr - wl).Length);
            }
            Assert.Less(maxGap, 1e-3, "shared edges must be sub-millimetre");
        }

        [Test]
        public void Altitudes_StayWithinOceanAndMax()
        {
            int n = PatchMeshBuilder.GridSize;
            double lo = double.MaxValue, hi = 0;
            foreach (var pid in new[] { new PatchId(2,3,1,2), new PatchId(4,5,9,20), new PatchId(1,7,60,100) })
            {
                var m = PatchMeshBuilder.Build(Verdane, pid);
                for (int i = 0; i < n * n; i++) // interior only — skirts dive on purpose
                {
                    var w = new Vector3d(m.Vertices[i*3], m.Vertices[i*3+1], m.Vertices[i*3+2]) + m.Center;
                    lo = Math.Min(lo, w.Length); hi = Math.Max(hi, w.Length);
                }
            }
            // 5 cm tolerance: float reconstruction noise on SHALLOW patches (relative coords ~80 km).
            Assert.GreaterOrEqual(lo, Verdane.RadiusM - 0.05, "ocean clamps the floor");
            Assert.LessOrEqual(hi, Verdane.RadiusM + Verdane.MaxAltitudeM * 1.05);
        }

        [Test]
        public void Lod_FewPatchesInOrbit_MaxDepthOnTheGround()
        {
            int maxDepth = LodSelector.MaxDepthFor(Verdane);
            var orbit = LodSelector.Select(Verdane, new Vector3d(0, 0, Verdane.RadiusM * 3), maxDepth);
            Assert.LessOrEqual(orbit.Count, 60, "near face subdividing at 3R is expected geometry");

            var ground = LodSelector.Select(Verdane, new Vector3d(0, 0, Verdane.RadiusM + 50), maxDepth);
            Assert.Less(ground.Count, 900);
            Assert.AreEqual(maxDepth, ground.Max(p => p.Depth), "closest patch reaches max depth");
        }

        [Test]
        public void DeepPatch_IsSane_AndFloatSafe()
        {
            int maxDepth = LodSelector.MaxDepthFor(Verdane);
            var deep = PatchMeshBuilder.Build(Verdane,
                new PatchId(4, (byte)maxDepth, (1 << maxDepth) / 2, (1 << maxDepth) / 2));
            Assert.IsTrue(deep.Triangles.All(t => t >= 0 && t < deep.VertexCount));
            Assert.IsFalse(deep.Vertices.Any(float.IsNaN));

            float span = 0;
            for (int i = 0; i < deep.VertexCount; i++)
                span = Math.Max(span, Math.Abs(deep.Vertices[i*3]) + Math.Abs(deep.Vertices[i*3+1]));
            Assert.Less(span, 500f, "patch-relative vertices keep float error sub-millimetre");
        }
    }
}
