#nullable enable annotations

using UnityEngine;
using KSPClone.SimCore;

namespace KSPClone.Client
{
    /// <summary>
    /// Cockpit instrument HUD: a throttle bar, live orbital elements
    /// (apoapsis / periapsis / period, recovered client-side from the snapshot
    /// state vector via <see cref="StateVectorToOrbit"/> so they track the real
    /// flown orbit, not the stale handshake elements), and an artificial horizon
    /// driven by the vessel's authoritative attitude (ADR-0019). Presentation
    /// only — reads replicated/predicted state, holds no authority. Hidden while
    /// the VAB or map screens own the display.
    /// </summary>
    [RequireComponent(typeof(ClientBootstrap))]
    public sealed class CockpitHud : MonoBehaviour
    {
        private ClientBootstrap _c = null!;
        private Texture2D _sky = null!, _ground = null!, _white = null!, _dark = null!, _green = null!;

        private void Awake() => _c = GetComponent<ClientBootstrap>();

        private static Texture2D Solid(Color c)
        {
            var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t;
        }

        private void EnsureTex()
        {
            if (_sky != null) return;
            _sky = Solid(new Color(0.25f, 0.5f, 0.85f));
            _ground = Solid(new Color(0.45f, 0.32f, 0.18f));
            _white = Solid(Color.white);
            _dark = Solid(new Color(0f, 0f, 0f, 0.5f));
            _green = Solid(new Color(0.3f, 0.9f, 0.4f));
        }

        private void OnGUI()
        {
            if (_c == null || _c.Peer == null) return;
            if (_c.VabOpen || _c.MapOpen) return; // those screens own the display
            var flight = _c.Flight;
            if (flight.ControlledVesselId is not VesselId id) return;
            if (flight.ControlledState.Position.LengthSquared < 1.0) return;

            EnsureTex();
            DrawThrottle();
            DrawPropulsion(id);
            DrawOrbit(id);
            DrawHorizon(id);
        }

        private void DrawPropulsion(VesselId id)
        {
            if (!_c.Peer.TryGetPropulsion(id, out var p)) return;
            double dry = p.MassKg - p.PropellantKg;
            double dv = (p.PropellantKg > 0.0 && dry > 0.0)
                ? p.IspSeconds * 9.80665 * System.Math.Log(p.MassKg / dry)
                : 0.0;

            var r = new Rect(Screen.width - 260, Screen.height - 430, 250, 100);
            GUILayout.BeginArea(r, GUI.skin.box);
            GUILayout.Label("== PROPULSION ==");
            GUILayout.Label($"fuel : {p.PropellantKg:F0} kg");
            GUILayout.Label($"mass : {p.MassKg / 1000.0:F2} t");
            GUILayout.Label($"Δv   : {dv:F0} m/s");
            GUILayout.EndArea();
        }

        private void DrawThrottle()
        {
            float t = Mathf.Clamp01(_c.Throttle);
            var bar = new Rect(20, Screen.height / 2f - 90, 22, 180);
            GUI.DrawTexture(bar, _dark);
            GUI.DrawTexture(new Rect(bar.x, bar.y + bar.height * (1f - t), bar.width, bar.height * t), _green);
            GUI.Label(new Rect(bar.x - 6, bar.yMax + 4, 80, 20), $"THR {t * 100f:F0}%");
        }

        // Recover the live orbit around the current SOI parent from the world
        // state vector, so Ap/Pe/period reflect the flown trajectory.
        private void DrawOrbit(VesselId id)
        {
            var reg = _c.SeedBodies;
            var peer = _c.Peer;
            if (reg == null || !peer.World.Vessels.TryGetValue(id, out var hv)) return;
            var parent = hv.Orbit.ParentBody;
            if (!reg.TryGet(parent, out var body)) return;

            double t = _c.Flight.ServerGameTime;
            double mu = body.GravParameterMu;
            var parentPos = reg.WorldPositionOf(parent, t);
            var parentVel = ParentWorldVelocity(reg, parent, t);
            var relPos = _c.Flight.ControlledState.Position - parentPos;
            var relVel = _c.Flight.ControlledState.Velocity - parentVel;

            double altitude = relPos.Length - body.Radius;
            string ap, pe, per;
            try
            {
                var o = StateVectorToOrbit.Convert(relPos, relVel, mu, t, parent);
                ap = Fmt(o.SemiMajorAxis * (1 + o.Eccentricity) - body.Radius);
                pe = Fmt(o.SemiMajorAxis * (1 - o.Eccentricity) - body.Radius);
                per = FmtTime(o.Period(mu));
            }
            catch (System.NotSupportedException)
            {
                ap = pe = "—"; per = "escape"; // hyperbolic: StateVectorToOrbit is elliptic-only
            }

            var r = new Rect(Screen.width - 260, Screen.height - 300, 250, 120);
            GUILayout.BeginArea(r, GUI.skin.box);
            GUILayout.Label("== ORBIT ==");
            GUILayout.Label($"body     : {parent}");
            GUILayout.Label($"altitude : {Fmt(altitude)}");
            GUILayout.Label($"apoapsis : {ap}");
            GUILayout.Label($"periapsis: {pe}");
            GUILayout.Label($"period   : {per}");
            GUILayout.EndArea();
        }

        // World velocity of a body (its orbital motion), for the parent-relative
        // state vector. Root/origin has zero velocity.
        private static Vector3d ParentWorldVelocity(BodyRegistry reg, CelestialBodyId id, double t)
        {
            if (!reg.TryGet(id, out var b) || b.OrbitAroundParent is null) return Vector3d.Zero;
            var (_, _, _, worldVel) = KeplerPropagator.WorldFrameStateAt(b.OrbitAroundParent, t, reg);
            return worldVel;
        }

        private void DrawHorizon(VesselId id)
        {
            var reg = _c.SeedBodies;
            if (reg == null || !_c.Peer.World.Vessels.TryGetValue(id, out var hv)) return;
            double t = _c.Flight.ServerGameTime;
            var up3 = _c.Flight.ControlledState.Position - reg.WorldPositionOf(hv.Orbit.ParentBody, t);
            if (up3.LengthSquared < 1.0) return;
            var up = new Vector3((float)up3.X, (float)up3.Y, (float)up3.Z).normalized;

            var q = ToUnity(_c.Flight.ControlledState.Orientation);
            var nose = q * Vector3.up;      // vessel +Y = nose/thrust axis
            var right = q * Vector3.right;

            float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(nose, up), -1f, 1f)) * Mathf.Rad2Deg;
            var heading = Vector3.ProjectOnPlane(nose, up);
            float roll = 0f;
            if (heading.sqrMagnitude > 1e-6f)
            {
                var levelRight = Vector3.Cross(up, heading.normalized).normalized;
                roll = Vector3.SignedAngle(levelRight, Vector3.ProjectOnPlane(right, nose), nose);
            }

            const float size = 180f;
            var box = new Rect(Screen.width / 2f - size / 2f, Screen.height - size - 12f, size, size);
            GUI.Box(box, GUIContent.none);
            GUI.BeginGroup(box);
            var center = new Vector2(size / 2f, size / 2f);
            var m = GUI.matrix;
            GUIUtility.RotateAroundPivot(-roll, center);
            float ppd = 2.2f;                    // pixels per degree of pitch
            float off = pitch * ppd;
            // Sky above the horizon, ground below; both shifted by pitch.
            GUI.DrawTexture(new Rect(-size, -size + center.y + off, size * 3f, size * 1.5f), _sky);
            GUI.DrawTexture(new Rect(-size, center.y + off, size * 3f, size * 1.5f), _ground);
            GUI.DrawTexture(new Rect(-size, center.y + off - 1f, size * 3f, 2f), _white); // horizon line
            GUI.matrix = m;
            // Fixed aircraft reference: a small centre mark.
            GUI.DrawTexture(new Rect(center.x - 22f, center.y - 1f, 44f, 2f), _green);
            GUI.EndGroup();
            GUI.Label(new Rect(box.x, box.y - 18f, size, 18f),
                $"pitch {pitch:+0;-0;0}°   roll {roll:+0;-0;0}°");
        }

        private static Quaternion ToUnity(Quaterniond q) =>
            new((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);

        private static string Fmt(double metres) =>
            System.Math.Abs(metres) < 10_000.0 ? $"{metres:F0} m" : $"{metres / 1000.0:F1} km";

        private static string FmtTime(double s)
        {
            if (double.IsNaN(s) || double.IsInfinity(s) || s <= 0) return "—";
            if (s < 60) return $"{s:F0} s";
            if (s < 3600) return $"{s / 60.0:F1} min";
            return $"{s / 3600.0:F1} h";
        }
    }
}
