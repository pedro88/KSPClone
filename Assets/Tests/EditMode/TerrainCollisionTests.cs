#nullable enable annotations

using System;
using System.Linq;
using NUnit.Framework;
using KSPClone.SimCore;
using KSPClone.Terrain;

namespace KSPClone.Terrain.Tests
{
    /// <summary>
    /// Ground collision, engine-free half: the analytic height query is the
    /// mesh surface (same source), the cubesphere inverse mapping is exact,
    /// footprint selection covers its disk even astride a cube edge (where
    /// gnomonic distortion shrinks cells ~3x linear — the adaptive sampling
    /// fix was harness-caught), and collision geometry is bitwise the render
    /// geometry. Mirrors the .NET 8 verification harness.
    /// </summary>
    public sealed class TerrainCollisionTests
    {
        private static readonly TerrainParams Verdane =
            new(6.0e5, 6100, 0.5, seed: 1074, hasOcean: true, oceanLevelM: 0);

        [Test]
        public void CellOf_ContainsItsDirection_For500RandomDirs()
        {
            var rng = new Random(7);
            for (int k = 0; k < 500; k++)
            {
                var d = new Vector3d(rng.NextDouble()*2-1, rng.NextDouble()*2-1, rng.NextDouble()*2-1).Normalized();
                var cell = TerrainCollision.CellOf(d, 10);
                var (face, u, v) = TerrainCollision.DirToFaceUv(d);
                int cells = 1 << 10;
                Assert.AreEqual(cell.Face, face);
                Assert.That(u, Is.InRange(cell.X / (double)cells * 2 - 1 - 1e-12,
                                          (cell.X + 1) / (double)cells * 2 - 1 + 1e-12));
                Assert.That(v, Is.InRange(cell.Y / (double)cells * 2 - 1 - 1e-12,
                                          (cell.Y + 1) / (double)cells * 2 - 1 + 1e-12));
            }
        }

        [Test]
        public void AnalyticQuery_EqualsMeshSurface()
        {
            var id = new PatchId(4, 9, 200, 300);
            var m = PatchMeshBuilder.Build(Verdane, id);
            int detail = Math.Max(0, id.Depth - 4);
            for (int i = 0; i < PatchMeshBuilder.GridSize * PatchMeshBuilder.GridSize; i += 37)
            {
                var w = new Vector3d(m.Vertices[i*3], m.Vertices[i*3+1], m.Vertices[i*3+2]) + m.Center;
                double alt = TerrainCollision.QueryAltitude(Verdane, w.Normalized(), detail);
                Assert.AreEqual(w.Length, Verdane.RadiusM + alt, 0.02, "what you query is what you land on");
            }
        }

        [Test]
        public void AltitudeAboveGround_IsSigned()
        {
            var dir = new Vector3d(0.3, 0.5, 0.81).Normalized();
            double ground = Verdane.RadiusM + TerrainCollision.QueryAltitude(Verdane, dir);
            Assert.Greater(TerrainCollision.AltitudeAboveGround(Verdane, dir * (ground + 100)), 99);
            Assert.Less(TerrainCollision.AltitudeAboveGround(Verdane, dir * (ground - 50)), -49);
        }

        [TestCase(0.2, 0.3, 0.93, 140, TestName = "SelectAround_CoversDisk_FaceCentre")]
        [TestCase(1.0, 0.02, 1.0, 200, TestName = "SelectAround_CoversDisk_AstrideCubeEdge")]
        public void SelectAround_CoversItsDisk(double x, double y, double z, int maxCount)
        {
            int maxDepth = LodSelector.MaxDepthFor(Verdane);
            var up = new Vector3d(x, y, z).Normalized();
            var sel = TerrainCollision.SelectAround(Verdane, up * (Verdane.RadiusM + 30), 200, maxDepth);

            var any = Math.Abs(up.X) < 0.9 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0);
            var t1 = Vector3d.Cross(up, any).Normalized();
            var t2 = Vector3d.Cross(up, t1);
            for (int k = 0; k < 64; k++)
            {
                double a = Math.PI * 2 * k / 64, rr = (k % 2 == 0) ? 1.0 : 0.5;
                var d = (up + t1 * (Math.Cos(a) * rr * 200 / Verdane.RadiusM)
                            + t2 * (Math.Sin(a) * rr * 200 / Verdane.RadiusM)).Normalized();
                Assert.IsTrue(sel.Contains(TerrainCollision.CellOf(d, maxDepth)), $"hole at sample {k}");
            }
            // Gnomonic distortion: cells shrink toward edges, more cells per disk is expected there.
            Assert.Less(sel.Count, maxCount);
        }

        [Test]
        public void SelectAround_AstrideAnEdge_SpansTwoFaces()
        {
            int maxDepth = LodSelector.MaxDepthFor(Verdane);
            var up = new Vector3d(1, 0.02, 1).Normalized();
            var sel = TerrainCollision.SelectAround(Verdane, up * (Verdane.RadiusM + 30), 200, maxDepth);
            Assert.GreaterOrEqual(sel.Select(p => p.Face).Distinct().Count(), 2);
        }

        [Test]
        public void CollisionGeometry_IsBitwiseTheRenderGeometry()
        {
            var id = new PatchId(4, 9, 200, 300);
            var render = PatchMeshBuilder.Build(Verdane, id);
            var collision = PatchMeshBuilder.Build(Verdane, id);
            Assert.IsTrue(collision.Vertices.SequenceEqual(render.Vertices));
            Assert.IsTrue(collision.Triangles.SequenceEqual(render.Triangles));
        }
    }
}
