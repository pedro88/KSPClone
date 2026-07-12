#nullable enable annotations

using System;
using System.Collections.Generic;
using KSPClone.SimCore;

namespace KSPClone.Terrain
{
    /// <summary>
    /// Server-side terrain collision support, engine-free half:
    ///
    /// 1. <see cref="QueryAltitude"/> / <see cref="AltitudeAboveGround"/> —
    ///    the analytic height field as the single source of truth. Cheap
    ///    enough for gameplay checks (landing-gear contact prediction,
    ///    distress "no safe landing" evaluation, warp-safety near ground)
    ///    without touching any mesh.
    ///
    /// 2. <see cref="SelectAround"/> — the max-depth patch set covering a
    ///    disk around a body-local position (a physics bubble's footprint),
    ///    face-crossing safe. The server diffs this set and wraps each patch
    ///    in a MeshCollider (TerrainColliderManager).
    ///
    /// Correctness rule: collision geometry is PatchMeshBuilder output — the
    /// exact same builder, seed and grid as the render mesh, so what you see
    /// is bitwise what you land on. Skirts are kept: they only ever add
    /// matter below the surface and close hairline borders against tunnelling.
    /// </summary>
    public static class TerrainCollision
    {
        /// <summary>Terrain altitude (m above the reference sphere) along a unit direction.</summary>
        public static double QueryAltitude(in TerrainParams p, Vector3d unitDir, int detailOctaves = 4)
            => HeightField.AltitudeM(p, unitDir.X, unitDir.Y, unitDir.Z, detailOctaves);

        /// <summary>
        /// Height of a body-local position above the local terrain surface
        /// (negative = below ground). The one call gameplay systems need.
        /// </summary>
        public static double AltitudeAboveGround(in TerrainParams p, Vector3d bodyLocalPos)
        {
            double r = bodyLocalPos.Length;
            if (r <= 0) return -p.RadiusM;
            var dir = bodyLocalPos * (1.0 / r);
            return r - (p.RadiusM + QueryAltitude(p, dir));
        }

        /// <summary>
        /// Inverse of the cubesphere face mapping: unit direction to
        /// (face, u, v) with u,v in [-1, 1]. Must stay the exact inverse of
        /// PatchMeshBuilder's FaceDir conventions.
        /// </summary>
        public static (byte face, double u, double v) DirToFaceUv(Vector3d d)
        {
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            if (ax >= ay && ax >= az)
            {
                return d.X > 0
                    ? ((byte)0, -d.Z / d.X,  d.Y / d.X)
                    : ((byte)1,  d.Z / -d.X, d.Y / -d.X);
            }
            if (ay >= ax && ay >= az)
            {
                return d.Y > 0
                    ? ((byte)2,  d.X / d.Y, -d.Z / d.Y)
                    : ((byte)3,  d.X / -d.Y, d.Z / -d.Y);
            }
            return d.Z > 0
                ? ((byte)4,  d.X / d.Z,  d.Y / d.Z)
                : ((byte)5, -d.X / -d.Z, d.Y / -d.Z);
        }

        /// <summary>The max-depth cell containing a unit direction.</summary>
        public static PatchId CellOf(Vector3d unitDir, int depth)
        {
            var (face, u, v) = DirToFaceUv(unitDir);
            int cells = 1 << depth;
            int x = (int)Math.Clamp(Math.Floor((u + 1.0) * 0.5 * cells), 0, cells - 1);
            int y = (int)Math.Clamp(Math.Floor((v + 1.0) * 0.5 * cells), 0, cells - 1);
            return new PatchId(face, (byte)depth, x, y);
        }

        /// <summary>
        /// Max-depth patches covering a disk of <paramref name="radiusM"/>
        /// around a body-local position. Sampling based (centre + two rings),
        /// which is face-crossing safe by construction: every sampled ground
        /// direction maps to its own cell, then the set is deduplicated and
        /// padded with each sample's 3x3 neighbourhood so fast movers never
        /// meet an uncovered border between two selection ticks.
        /// </summary>
        public static HashSet<PatchId> SelectAround(
            in TerrainParams p, Vector3d bodyLocalPos, double radiusM, int depth)
        {
            var result = new HashSet<PatchId>();
            double r = bodyLocalPos.Length;
            if (r <= 0) return result;
            var up = bodyLocalPos * (1.0 / r);

            // Local tangent basis.
            var any = Math.Abs(up.X) < 0.9 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0);
            var t1 = Vector3d.Cross(up, any).Normalized();
            var t2 = Vector3d.Cross(up, t1);

            // Adaptive sampling: gnomonic distortion shrinks cells toward cube
            // edges (down to ~1/3 linear at a corner), so the sample step must
            // follow the SMALLEST possible cell, not the face-centre one —
            // a fixed 8-per-ring pattern leaves uncovered holes near edges
            // (caught by the verification harness).
            double cellArcM = (Math.PI / 2.0) / (1 << depth) * p.RadiusM;
            double step = cellArcM / 3.0;
            for (double rr = 0; rr <= radiusM + 1e-9; rr += Math.Max(step, 1e-3))
            {
                int nAng = Math.Max(1, (int)Math.Ceiling(2.0 * Math.PI * rr / Math.Max(step, 1e-3)));
                for (int k = 0; k < nAng; k++)
                {
                    double a = 2.0 * Math.PI * k / nAng;
                    double angular = rr / p.RadiusM;
                    var dir = (up + t1 * (Math.Cos(a) * angular) + t2 * (Math.Sin(a) * angular)).Normalized();
                    AddWithNeighbours(p, dir, CellOf(dir, depth), depth, result);
                }
            }
            return result;
        }

        private static void AddWithNeighbours(in TerrainParams p, Vector3d dir, PatchId cell, int depth, HashSet<PatchId> outSet)
        {
            outSet.Add(cell);
            // 3x3 neighbourhood via direction nudges: crossing cube-face edges
            // falls out naturally because each nudged direction re-resolves
            // its own face — no face-adjacency table to get wrong.
            double cellAngle = (Math.PI / 2.0) / (1 << depth);
            var (_, u, v) = DirToFaceUv(dir);
            var upDir = dir;
            var any = Math.Abs(upDir.X) < 0.9 ? new Vector3d(1, 0, 0) : new Vector3d(0, 1, 0);
            var t1 = Vector3d.Cross(upDir, any).Normalized();
            var t2 = Vector3d.Cross(upDir, t1);
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                var nd = (upDir + t1 * (dx * cellAngle) + t2 * (dy * cellAngle)).Normalized();
                outSet.Add(CellOf(nd, depth));
            }
        }
    }
}
