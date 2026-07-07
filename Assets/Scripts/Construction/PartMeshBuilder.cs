#nullable enable annotations

using System;
using System.Collections.Generic;

namespace KSPClone.Construction
{
    /// <summary>
    /// Engine-free procedural geometry for VAB part presentation. Builds a
    /// lathe (surface of revolution) or box per part family, sized from the
    /// content geometry (HeightM/RadiusM), and returns raw arrays a client
    /// wraps into a UnityEngine.Mesh. Pure math in Construction so it is
    /// unit-testable outside Unity (same rule as the rest of the assembly).
    ///
    /// Shape families mirror the content mesh generator (gen_meshes.py in the
    /// data-pack sources): tanks are cylinders with rim collars, engines are
    /// parabolic bells under a mount plate, pods are rounded frusta, nose
    /// cones and fairings are ogives, SRBs are cylinder+cone+nozzle. Boxy
    /// categories (electrical, control, science…) stay boxes.
    ///
    /// Convention: Y up, origin at the part's vertical centre — matching how
    /// VabPreview positions bodies at CenterY. All dimensions in metres.
    /// </summary>
    public static class PartMeshBuilder
    {
        public readonly struct MeshData
        {
            /// <summary>Interleaved xyz, length = 3 * vertex count.</summary>
            public readonly float[] Vertices;
            public readonly int[] Triangles;

            public MeshData(float[] vertices, int[] triangles)
            {
                Vertices = vertices; Triangles = triangles;
            }

            public int VertexCount => Vertices.Length / 3;
        }

        private const int Segments = 32;
        private static readonly double Sqrt2 = Math.Sqrt(2.0);

        public static MeshData Build(PartType type)
        {
            double h = type.HeightM, r = type.RadiusM;
            var id = type.Id.Value;

            return type.Category switch
            {
                "fuel_tank"  => Lathe(TankProfile(r, h)),
                "engine"     => Lathe(EngineBellProfile(r, h)),
                "srb"        => Lathe(SrbProfile(r, h)),
                "command"    => Lathe(PodProfile(r, h), id == "probe_core" ? 8 : Segments),
                "structural" => id.StartsWith("adapter", StringComparison.Ordinal)
                                    ? Lathe(FrustumProfile(r, r * 0.5, h))
                                    : Lathe(DecouplerProfile(r, h)),
                "aero"       => id.StartsWith("fin", StringComparison.Ordinal)
                                    ? Box(r * 2.0, h, h * 0.06)
                                    : Lathe(OgiveProfile(r, h)),
                "recovery"   => id.StartsWith("heatshield", StringComparison.Ordinal)
                                    ? Lathe(DecouplerProfile(r, h))
                                    : Lathe(DomeProfile(r, h)),
                "isru"       => id.StartsWith("drill", StringComparison.Ordinal)
                                    ? Lathe(DrillProfile(r, h), 10)
                                    : Lathe(TankProfile(r, h)),
                "thermal"    => Box(r * 2.0, h, r * 0.4),
                "electrical" or "control" or "science" or "utility"
                             => id == "solar_panel_1x6"
                                    ? Box(r * 2.0, h, r * 0.4)                       // flat panel: width is the envelope
                                    : id is "reaction_wheel_s" or "docking_port_s" or "grappin" or "landing_leg"
                                        ? Lathe(CylinderProfile(r, h))               // round by nature
                                        : Box(r * Sqrt2, h, r * Sqrt2),              // boxes inscribed in the radius
                _            => Lathe(CylinderProfile(r, h)),
            };
        }

        // ------------------------------------------------------------------
        // Profiles: (radius, y) pairs, bottom to top, first and last on the
        // axis (radius 0) so the lathe closes. y spans [-h/2, +h/2].
        // ------------------------------------------------------------------

        private static (double r, double y)[] CylinderProfile(double r, double h) => new[]
        {
            (0.0, -h/2), (r, -h/2), (r, h/2), (0.0, h/2),
        };

        private static (double r, double y)[] TankProfile(double r, double h)
        {
            // Cylinder with chamfered end collars and a few raised band ribs down
            // the body — reads as a segmented fuel tank rather than a bare tube.
            double rim = r * 0.04, b = -h / 2, t = h / 2;
            double bodyB = b + h * 0.07, bodyT = t - h * 0.07;
            var pts = new List<(double, double)>
            {
                (0.0, b), (r - rim, b), (r, b + rim), (r, bodyB),
            };
            const int ribs = 4;
            double rr = h * 0.006;                 // half-height of each rib
            for (int i = 1; i < ribs; i++)
            {
                double y = bodyB + (bodyT - bodyB) * i / ribs;
                pts.Add((r * 0.965, y - rr));      // recessed body
                pts.Add((r,          y));          // raised band
                pts.Add((r * 0.965, y + rr));
            }
            pts.Add((r, bodyT));
            pts.Add((r, t - rim));
            pts.Add((r - rim, t));
            pts.Add((0.0, t));
            return pts.ToArray();
        }

        private static (double r, double y)[] EngineBellProfile(double r, double h)
        {
            // Mount plate on top quarter, parabolic bell below (throat -> exit).
            double top = h / 2, mountBottom = h / 2 - h * 0.25;
            double throatR = r * 0.28, exitR = r * 0.88;
            var pts = new List<(double, double)>
            {
                (0.0, top), (r * 0.55, top), (r * 0.55, mountBottom), (throatR, mountBottom),
            };
            const int steps = 8;
            for (int i = 1; i <= steps; i++)
            {
                double t = i / (double)steps;
                double br = throatR + (exitR - throatR) * Math.Pow(t, 1.7);
                double by = mountBottom - (mountBottom - (-h / 2)) * t;
                pts.Add((br, by));
            }
            pts.Add((exitR * 0.94, -h / 2));      // lip thickness
            pts.Add((throatR * 0.9, mountBottom)); // inner wall back up
            pts.Add((0.0, mountBottom));
            return pts.ToArray();
        }

        private static (double r, double y)[] SrbProfile(double r, double h)
        {
            // nozzle 8% · body 74% · nose cone 18% of total height.
            double b = -h / 2;
            double nozzleTop = b + h * 0.08, bodyTop = nozzleTop + h * 0.74, tip = h / 2;
            return new[]
            {
                (0.0, b), (r * 0.55, b), (r * 0.35, nozzleTop), (r, nozzleTop),
                (r, bodyTop), (r * 0.5, tip - (tip - bodyTop) * 0.15), (0.0, tip),
            };
        }

        private static (double r, double y)[] PodProfile(double r, double h)
        {
            double b = -h / 2, t = h / 2;
            return new[]
            {
                (0.0, b), (r, b), (r, b + h*0.10), (r*0.92, b + h*0.22),  // base + heat-shield shoulder
                (r*0.55, t - h*0.12), (r*0.34, t - h*0.02),              // tapered body to the neck
                (r*0.30, t), (0.0, t),
            };
        }

        private static (double r, double y)[] OgiveProfile(double r, double h)
        {
            // Denser sampling of the ogive curve so the nose reads smooth, not faceted.
            double b = -h / 2;
            return new[]
            {
                (0.0, b), (r, b), (r*0.95, b + h*0.15), (r*0.82, b + h*0.35),
                (r*0.62, b + h*0.58), (r*0.38, b + h*0.78), (r*0.16, b + h*0.93), (0.0, h/2),
            };
        }

        private static (double r, double y)[] DomeProfile(double r, double h)
        {
            double b = -h / 2;
            return new[]
            {
                (0.0, b), (r, b), (r*0.9, b + h*0.6), (r*0.4, b + h*0.92), (0.0, h/2),
            };
        }

        private static (double r, double y)[] DecouplerProfile(double r, double h)
        {
            double flange = r * 0.06, b = -h / 2, t = h / 2;
            return new[]
            {
                (0.0, b), (r, b), (r + flange, b + h*0.25), (r + flange, t - h*0.25), (r, t), (0.0, t),
            };
        }

        private static (double r, double y)[] FrustumProfile(double rBottom, double rTop, double h) => new[]
        {
            (0.0, -h/2), (rBottom, -h/2), (rTop, h/2), (0.0, h/2),
        };

        private static (double r, double y)[] DrillProfile(double r, double h)
        {
            double b = -h / 2, t = h / 2;
            return new[]
            {
                (0.0, b), (r*0.35, b), (r*0.5, b + h*0.15), (r, t - h*0.2), (r, t), (0.0, t),
            };
        }

        // ------------------------------------------------------------------
        // Lathe: revolve a profile around Y. Rings share the seam column
        // (indices wrap) — no UVs needed for the flat-shaded VAB view.
        // ------------------------------------------------------------------
        private static MeshData Lathe((double r, double y)[] profile, int segments = Segments)
        {
            int rings = profile.Length;
            var verts = new float[rings * segments * 3];
            for (int i = 0; i < rings; i++)
            {
                var (pr, py) = profile[i];
                for (int s = 0; s < segments; s++)
                {
                    double a = 2.0 * Math.PI * s / segments;
                    int v = (i * segments + s) * 3;
                    verts[v]     = (float)(pr * Math.Cos(a));
                    verts[v + 1] = (float)py;
                    verts[v + 2] = (float)(pr * Math.Sin(a));
                }
            }

            var tris = new List<int>(rings * segments * 6);
            for (int i = 0; i < rings - 1; i++)
            {
                bool bothOnAxis = profile[i].r <= 0.0 && profile[i + 1].r <= 0.0;
                if (bothOnAxis) continue;
                for (int s = 0; s < segments; s++)
                {
                    int sn = (s + 1) % segments;
                    int a = i * segments + s,  b = i * segments + sn;
                    int c = (i + 1) * segments + s, d = (i + 1) * segments + sn;
                    // wind so outward faces are clockwise when seen from outside (Unity front face)
                    if (profile[i + 1].r > 0.0) { tris.Add(a); tris.Add(d); tris.Add(c); }
                    if (profile[i].r > 0.0)     { tris.Add(a); tris.Add(b); tris.Add(d); }
                }
            }
            return new MeshData(verts, tris.ToArray());
        }

        private static MeshData Box(double sx, double sy, double sz)
        {
            float x = (float)(sx / 2), y = (float)(sy / 2), z = (float)(sz / 2);
            var v = new float[]
            {
                -x,-y,-z,  x,-y,-z,  x, y,-z, -x, y,-z,
                -x,-y, z,  x,-y, z,  x, y, z, -x, y, z,
            };
            var t = new int[]
            {
                0,2,1, 0,3,2,  4,5,6, 4,6,7,  0,1,5, 0,5,4,
                2,3,7, 2,7,6,  1,2,6, 1,6,5,  3,0,4, 3,4,7,
            };
            return new MeshData(v, t);
        }
    }
}
