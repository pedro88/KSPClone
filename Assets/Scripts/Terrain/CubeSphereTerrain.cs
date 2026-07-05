#nullable enable annotations

using System;
using System.Collections.Generic;
using KSPClone.SimCore;

namespace KSPClone.Terrain
{
    /// <summary>
    /// Runtime planetary terrain: a quadtree-per-face cubesphere whose patches
    /// are generated on demand from the content terrain parameters (roughness,
    /// max_altitude_m, seed…). Engine-free by the SimCore rule: pure math and
    /// arrays here, the client wraps patches into UnityEngine.Mesh.
    ///
    /// Precision model (matches the floating-origin strategy): patch centres
    /// are computed in doubles; vertices are stored as floats RELATIVE to the
    /// patch centre, so float error stays sub-millimetre even on a 600 km body.
    ///
    /// Crack policy: adjacent patches of the SAME depth share bitwise-identical
    /// edge vertices (grid coordinates are face-global doubles). Across depth
    /// changes, every patch drops a vertical skirt — the standard KSP-like
    /// answer, cheap and watertight to the eye.
    /// </summary>
    public readonly struct TerrainParams
    {
        public readonly double RadiusM;
        public readonly double MaxAltitudeM;
        public readonly double Roughness;      // 0..1, matches content terrain.roughness
        public readonly long Seed;
        public readonly bool HasOcean;
        public readonly double OceanLevelM;    // altitude of the sea surface (content: 0)

        public TerrainParams(double radiusM, double maxAltitudeM, double roughness,
                             long seed, bool hasOcean = false, double oceanLevelM = 0.0)
        {
            RadiusM = radiusM; MaxAltitudeM = maxAltitudeM; Roughness = roughness;
            Seed = seed; HasOcean = hasOcean; OceanLevelM = oceanLevelM;
        }
    }

    /// <summary>
    /// Deterministic value-noise fBm — integer hash, identical on every
    /// client for a given seed (same construction as the content mesh
    /// generator, so runtime terrain agrees with the preview meshes).
    /// </summary>
    public static class Noise3D
    {
        private static double Hash(long ix, long iy, long iz, long seed)
        {
            long h = (ix * 374761393L + iy * 668265263L + iz * 2147483647L + seed * 144665L) & 0x7fffffff;
            h = ((h ^ (h >> 13)) * 1274126177L) & 0x7fffffff;
            return ((h ^ (h >> 16)) % 65536) / 65536.0;
        }

        public static double Value(double x, double y, double z, long seed)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
            long ix = (long)fx, iy = (long)fy, iz = (long)fz;
            double wx = Smooth(x - fx), wy = Smooth(y - fy), wz = Smooth(z - fz);

            double G(int dx, int dy, int dz) => Hash(ix + dx, iy + dy, iz + dz, seed);
            double x00 = Lerp(G(0,0,0), G(1,0,0), wx), x10 = Lerp(G(0,1,0), G(1,1,0), wx);
            double x01 = Lerp(G(0,0,1), G(1,0,1), wx), x11 = Lerp(G(0,1,1), G(1,1,1), wx);
            return Lerp(Lerp(x00, x10, wy), Lerp(x01, x11, wy), wz);
        }

        public static double Fbm(double x, double y, double z, long seed,
                                 int octaves, double lacunarity = 2.1, double gain = 0.5)
        {
            double total = 0, amp = 1, freq = 1, norm = 0;
            for (int o = 0; o < octaves; o++)
            {
                total += amp * Value(x * freq, y * freq, z * freq, seed + o * 101);
                norm += amp; amp *= gain; freq *= lacunarity;
            }
            return total / norm;
        }

        private static double Smooth(double t) => t * t * (3.0 - 2.0 * t);
        private static double Lerp(double a, double b, double t) => a + (b - a) * t;
    }

    /// <summary>Altitude (m above the sphere) for a unit direction on the body.</summary>
    public static class HeightField
    {
        /// <summary>
        /// Base fBm relief plus ridged detail octaves that fade in with depth —
        /// the low octaves match the preview meshes; the high octaves only
        /// exist up close. detailOctaves 0 == the preview's own frequency band.
        /// </summary>
        public static double AltitudeM(in TerrainParams p, double dx, double dy, double dz, int detailOctaves = 4)
        {
            double baseFreq = 2.5 + 3.5 * p.Roughness;
            double h = Noise3D.Fbm(dx * baseFreq, dy * baseFreq, dz * baseFreq, p.Seed, 6);
            double ridged = 1.0 - Math.Abs(2.0 * Noise3D.Fbm(dx * 7, dy * 7, dz * 7, p.Seed + 999, 4) - 1.0);
            double n = 0.75 * h + 0.25 * ridged * p.Roughness;          // ~[0,1], mean ~0.5

            // Close-range detail: small amplitude, high frequency.
            if (detailOctaves > 0)
            {
                double d = Noise3D.Fbm(dx * 220, dy * 220, dz * 220, p.Seed + 4242, detailOctaves) - 0.5;
                n += d * 0.03 * p.Roughness;
            }

            double alt = (n - 0.35) / 0.65 * p.MaxAltitudeM;             // same mapping as the preview
            if (p.HasOcean && alt < p.OceanLevelM) alt = p.OceanLevelM;  // sea clamps the floor
            return alt;
        }
    }

    /// <summary>Cube face (±X, ±Y, ±Z) and quadtree cell address at a depth.</summary>
    public readonly struct PatchId : IEquatable<PatchId>
    {
        public readonly byte Face;   // 0..5
        public readonly byte Depth;  // 0..MaxDepth
        public readonly int X, Y;    // cell coords in [0, 2^Depth)

        public PatchId(byte face, byte depth, int x, int y) { Face = face; Depth = depth; X = x; Y = y; }
        public bool Equals(PatchId o) => Face == o.Face && Depth == o.Depth && X == o.X && Y == o.Y;
        public override int GetHashCode() => HashCode.Combine(Face, Depth, X, Y);
        public override string ToString() => $"F{Face}/D{Depth}/{X},{Y}";
    }

    public readonly struct PatchMesh
    {
        public readonly Vector3d Center;      // body-local, double — the render anchor
        public readonly float[] Vertices;     // xyz relative to Center
        public readonly float[] Colors;       // rgb per vertex (palette by normalized height)
        public readonly int[] Triangles;
        public PatchMesh(Vector3d center, float[] v, float[] c, int[] t)
        { Center = center; Vertices = v; Colors = c; Triangles = t; }
        public int VertexCount => Vertices.Length / 3;
    }

    public static class PatchMeshBuilder
    {
        /// <summary>Verts per patch edge; 17 -> 16x16 quads + skirt ring.</summary>
        public const int GridSize = 17;
        private const double SkirtFraction = 0.02; // of patch arc length

        private static readonly (double r, double g, double b)[] DefaultPalette =
        {
            (0.35, 0.34, 0.35), (0.47, 0.47, 0.48), (0.61, 0.61, 0.62), (0.75, 0.75, 0.76),
        };

        /// <summary>Face-global uv of a grid point — shared edges are bitwise equal.</summary>
        private static (double u, double v) GridUv(in PatchId id, int i, int j)
        {
            double cells = 1 << id.Depth;
            double n = GridSize - 1;
            return ((id.X + i / n) / cells * 2.0 - 1.0,
                    (id.Y + j / n) / cells * 2.0 - 1.0);
        }

        private static Vector3d FaceDir(byte face, double u, double v)
        {
            Vector3d cube = face switch
            {
                0 => new Vector3d( 1, v, -u), 1 => new Vector3d(-1, v,  u),
                2 => new Vector3d( u,  1, -v), 3 => new Vector3d( u, -1,  v),
                4 => new Vector3d( u, v,   1), 5 => new Vector3d(-u, v, -1),
                _ => throw new ArgumentOutOfRangeException(nameof(face)),
            };
            return cube.Normalized(); // cube -> sphere
        }

        public static PatchMesh Build(in TerrainParams p, in PatchId id,
                                      (double r, double g, double b)[]? palette = null)
        {
            palette ??= DefaultPalette;
            const int n = GridSize;
            int detail = Math.Max(0, id.Depth - 4); // high-frequency octaves fade in with depth
            var (cu, cv) = GridUv(id, (n - 1) / 2, (n - 1) / 2);
            var centerDir = FaceDir(id.Face, cu, cv);
            var center = centerDir * (p.RadiusM + HeightField.AltitudeM(p, centerDir.X, centerDir.Y, centerDir.Z, detail));

            int ring = 4 * (n - 1);                       // skirt duplicates the border
            var verts = new float[(n * n + ring) * 3];
            var cols  = new float[(n * n + ring) * 3];
            var tris  = new List<int>(( (n - 1) * (n - 1) * 2 + ring * 2) * 3);

            // Interior grid.
            for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var (u, v) = GridUv(id, i, j);
                var dir = FaceDir(id.Face, u, v);
                double alt = HeightField.AltitudeM(p, dir.X, dir.Y, dir.Z, detail);
                var world = dir * (p.RadiusM + alt);
                var rel = world - center;
                int k = (j * n + i) * 3;
                verts[k] = (float)rel.X; verts[k+1] = (float)rel.Y; verts[k+2] = (float)rel.Z;

                double t = Clamp01(alt / Math.Max(p.MaxAltitudeM, 1.0) * 0.65 + 0.35);
                var (r, g, b) = SamplePalette(palette, t);
                bool sea = p.HasOcean && alt <= p.OceanLevelM + 1e-9;
                cols[k]   = sea ? 0.12f : (float)r;
                cols[k+1] = sea ? 0.27f : (float)g;
                cols[k+2] = sea ? 0.55f : (float)b;
            }
            for (int j = 0; j < n - 1; j++)
            for (int i = 0; i < n - 1; i++)
            {
                int a = j * n + i, b = a + 1, c = a + n, d = c + 1;
                tris.Add(a); tris.Add(c); tris.Add(b);
                tris.Add(b); tris.Add(c); tris.Add(d);
            }

            // Skirt: border vertices pushed toward the body centre.
            double patchArc = (Math.PI / 2.0) * p.RadiusM / (1 << id.Depth);
            double drop = patchArc * SkirtFraction + p.MaxAltitudeM * 0.02;
            int s = n * n;
            foreach (var (bi, bj) in BorderWalk(n))
            {
                int src = (bj * n + bi) * 3;
                var dir = new Vector3d(verts[src], verts[src+1], verts[src+2]) + center;
                var inward = dir.Normalized() * (-drop);
                int k = s * 3;
                verts[k] = verts[src] + (float)inward.X;
                verts[k+1] = verts[src+1] + (float)inward.Y;
                verts[k+2] = verts[src+2] + (float)inward.Z;
                cols[k] = cols[src]; cols[k+1] = cols[src+1]; cols[k+2] = cols[src+2];
                s++;
            }
            int sk = n * n;
            var border = new List<(int i, int j)>(BorderWalk(n));
            for (int e = 0; e < border.Count; e++)
            {
                var (bi, bj) = border[e];
                var (ci, cj) = border[(e + 1) % border.Count];
                int a = bj * n + bi, b = cj * n + ci;
                int a2 = sk + e, b2 = sk + (e + 1) % border.Count;
                tris.Add(a); tris.Add(a2); tris.Add(b);
                tris.Add(b); tris.Add(a2); tris.Add(b2);
            }

            return new PatchMesh(center, verts, cols, tris.ToArray());
        }

        private static IEnumerable<(int i, int j)> BorderWalk(int n)
        {
            for (int i = 0; i < n - 1; i++) yield return (i, 0);
            for (int j = 0; j < n - 1; j++) yield return (n - 1, j);
            for (int i = n - 1; i > 0; i--) yield return (i, n - 1);
            for (int j = n - 1; j > 0; j--) yield return (0, j);
        }

        private static (double, double, double) SamplePalette((double r, double g, double b)[] pal, double t)
        {
            double x = t * (pal.Length - 1);
            int i = Math.Min((int)x, pal.Length - 2);
            double f = x - i;
            return (pal[i].r + (pal[i+1].r - pal[i].r) * f,
                    pal[i].g + (pal[i+1].g - pal[i].g) * f,
                    pal[i].b + (pal[i+1].b - pal[i].b) * f);
        }

        private static double Clamp01(double x) => x < 0 ? 0 : x > 1 ? 1 : x;
    }

    /// <summary>
    /// Distance-driven quadtree selection: split while the observer is closer
    /// than <see cref="SplitFactor"/> patch sizes. Deterministic and pure —
    /// callers diff the returned set against live patches to spawn/despawn.
    /// </summary>
    public static class LodSelector
    {
        public const double SplitFactor = 3.0;

        public static int MaxDepthFor(in TerrainParams p, double targetEdgeMeters = 4.0)
        {
            // patch cell edge ~ (π/2 · R / 2^d) / (GridSize-1)
            double d = Math.Log(Math.PI / 2.0 * p.RadiusM / ((PatchMeshBuilder.GridSize - 1) * targetEdgeMeters), 2.0);
            return Math.Max(0, (int)Math.Ceiling(d));
        }

        public static List<PatchId> Select(in TerrainParams p, Vector3d observerBodyLocal, int maxDepth)
        {
            var result = new List<PatchId>(64);
            for (byte f = 0; f < 6; f++)
                Visit(p, new PatchId(f, 0, 0, 0), observerBodyLocal, maxDepth, result);
            return result;
        }

        private static void Visit(in TerrainParams p, in PatchId id, Vector3d obs, int maxDepth, List<PatchId> outList)
        {
            double cells = 1 << id.Depth;
            double u = (id.X + 0.5) / cells * 2.0 - 1.0;
            double v = (id.Y + 0.5) / cells * 2.0 - 1.0;
            Vector3d dir = id.Face switch
            {
                0 => new Vector3d( 1, v, -u), 1 => new Vector3d(-1, v,  u),
                2 => new Vector3d( u,  1, -v), 3 => new Vector3d( u, -1,  v),
                4 => new Vector3d( u, v,   1), _ => new Vector3d(-u, v, -1),
            };
            var centre = dir.Normalized() * p.RadiusM;
            double patchSize = Math.PI / 2.0 * p.RadiusM / cells;
            double dist = (obs - centre).Length;

            if (id.Depth < maxDepth && dist < patchSize * SplitFactor)
            {
                for (int dy = 0; dy <= 1; dy++)
                for (int dx = 0; dx <= 1; dx++)
                    Visit(p, new PatchId(id.Face, (byte)(id.Depth + 1), id.X * 2 + dx, id.Y * 2 + dy), obs, maxDepth, outList);
            }
            else outList.Add(id);
        }
    }
}
