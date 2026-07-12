#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// Line-of-sight test for a CommNet edge (M4-T02, COMMS-1): the segment
    /// between two nodes is blocked if it passes through any celestial body
    /// modelled as a sphere (centre = world position at the game-time, radius =
    /// the body's physical radius). A body one of the endpoints sits on is
    /// ignored (a surface station is not occluded by its own planet).
    /// </summary>
    public static class OcclusionTest
    {
        // Occlude only when the segment dips clearly inside the sphere, so a link
        // that just grazes a surface endpoint (dist ~ radius) stays clear. No
        // per-body skip is needed: the clamped closest-point lands on a surface
        // endpoint when the far end is above the horizon (clear) and moves inside
        // the body when it is behind it (occluded).
        private const double RadiusEpsilon = 0.999;

        /// <summary>True if the segment clears every celestial body.</summary>
        public static bool SegmentClear(Vector3d a, Vector3d b, BodyRegistry bodies, double gameTime)
        {
            var ab = b - a;
            double d2 = Vector3d.Dot(ab, ab);
            if (d2 <= 0.0) return true; // degenerate segment

            foreach (var body in bodies.Bodies.Values)
            {
                double r = body.Radius;
                if (r <= 0.0) continue;
                var c = bodies.WorldPositionOf(body.Id, gameTime);

                double t = Vector3d.Dot(c - a, ab) / d2;
                if (t < 0.0) t = 0.0; else if (t > 1.0) t = 1.0;
                var closest = a + ab * t;
                if ((closest - c).Length < r * RadiusEpsilon) return false; // segment pierces the body
            }
            return true;
        }
    }
}
