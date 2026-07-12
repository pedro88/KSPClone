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
        private ClientDebugOverlay _debug = null!;
        private Texture2D _sky = null!, _ground = null!, _white = null!, _dark = null!, _green = null!, _amber = null!, _cyan = null!, _red = null!;

        // Burn-guidance state (NAV-7): the vessel mass captured at ignition, so
        // the Δv delivered so far = Isp·g₀·ln(m₀/m_now) can be shown decreasing.
        // Keyed on the node time so a new/changed node re-captures.
        private double _burnNodeTime = double.NaN;
        private double _burnIgnitionMassKg;

        private const double G0 = 9.80665;

        private void Awake()
        {
            _c = GetComponent<ClientBootstrap>();
            _debug = GetComponent<ClientDebugOverlay>();
        }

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
            _amber = Solid(new Color(0.95f, 0.7f, 0.2f));
            _cyan = Solid(new Color(0.2f, 0.9f, 1f));
            _red = Solid(new Color(0.9f, 0.3f, 0.25f));
        }

        private void OnGUI()
        {
            if (_c == null || _c.Peer == null) return;
            if (_c.VabOpen || _c.MapOpen) return; // those screens own the display
            if (_debug != null && _debug.DebugVisible) return; // dev HUD owns the display (F1)
            var flight = _c.Flight;
            if (flight.ControlledVesselId is not VesselId id) return;
            if (flight.ControlledState.Position.LengthSquared < 1.0) return;

            EnsureTex();
            DrawClock();
            DrawThrottle();
            DrawLink(id);
            DrawPropulsion(id);
            DrawOrbit(id);
            DrawNodeMarker(id);
            DrawHorizon(id);
            DrawBurnGuidance(id);
        }

        // Authoritative CommNet link indicator (COMMS-1): green LINK / red
        // BLACKOUT. In blackout the ground/relay networked capabilities are cut
        // (COMMS-2), but a seated pilot still hand-flies (COMMS-3).
        private void DrawLink(VesselId id)
        {
            var link = _c.Peer.LinkOf(id);
            var box = new Rect(Screen.width / 2f - 60f, 8f, 120f, 22f);
            GUI.DrawTexture(box, link.IsLinked ? _green : _red);
            GUI.Label(new Rect(box.x + 8f, box.y + 2f, box.width, box.height),
                link.IsLinked ? "LINK" : "BLACKOUT");
        }

        private void DrawPropulsion(VesselId id)
        {
            if (!_c.Peer.TryGetPropulsion(id, out var p)) return;
            double dry = p.MassKg - p.PropellantKg;
            double dv = (p.PropellantKg > 0.0 && dry > 0.0)
                ? p.IspSeconds * 9.80665 * System.Math.Log(p.MassKg / dry)
                : 0.0;

            var r = new Rect(Screen.width - 260, Screen.height - 448, 250, 118);
            GUILayout.BeginArea(r, GUI.skin.box);
            GUILayout.Label("== PROPULSION ==");
            // Fuel gauge: remaining / full-tank capacity.
            float frac = p.CapacityKg > 0.0 ? (float)Mathf.Clamp01((float)(p.PropellantKg / p.CapacityKg)) : 0f;
            var gauge = GUILayoutUtility.GetRect(230, 16);
            GUI.DrawTexture(gauge, _dark);
            GUI.DrawTexture(new Rect(gauge.x, gauge.y, gauge.width * frac, gauge.height), frac < 0.15f ? _amber : _green);
            GUI.Label(new Rect(gauge.x + 6, gauge.y, gauge.width, gauge.height), $"fuel {p.PropellantKg:F0} / {p.CapacityKg:F0} kg");
            GUILayout.Label($"mass : {p.MassKg / 1000.0:F2} t");
            GUILayout.Label($"Δv   : {dv:F0} m/s");
            GUILayout.EndArea();
        }

        // Mission clock + warp indicator (WH-T01): top-left, so the crew always
        // sees whether game-time is advancing and at what warp rate.
        private void DrawClock()
        {
            double t = _c.Flight.ServerGameTime;
            double rate = _c.Flight.WarpRate;
            long total = t > 0 ? (long)t : 0;
            long days = total / 86400; total %= 86400;
            long h = total / 3600; total %= 3600;
            long m = total / 60; long s = total % 60;
            var box = new Rect(8f, 8f, 200f, 22f);
            GUI.DrawTexture(box, _dark);
            string warp = rate > 1.0001 ? $"  x{rate:0}" : "";
            GUI.Label(new Rect(box.x + 6f, box.y + 2f, box.width, box.height),
                $"T {days}d {h:00}:{m:00}:{s:00}{warp}");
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

        // Screen marker + range/ETA to the next targeted (replicated) maneuver
        // node. Projects the node's world position (where the vessel will be at
        // node time on its live orbit) through the active flight camera.
        private void DrawNodeMarker(VesselId id)
        {
            if (!_c.Peer.TryGetManeuverNode(id, out var node)) return;
            if (!TryLiveOrbit(id, out var orbit, out var parentPos)) return;

            double t = _c.Flight.ServerGameTime;
            Vector3d rel;
            try { var (p, _) = KeplerPropagator.StateAt(orbit, node.GameTime, _c.SeedBodies); rel = p; }
            catch (System.NotSupportedException) { return; }

            var nodeWorld = parentPos + rel;
            double dist = (nodeWorld - _c.Flight.ControlledState.Position).Length;
            double eta = node.GameTime - t;
            string etaStr = eta >= 0 ? $"T-{FmtTime(eta)}" : $"T+{FmtTime(-eta)}";
            string txt = $"NODE  {Fmt(dist)}  {etaStr}";

            var cam = Camera.main;
            if (cam == null) return;
            var local = _c.Flight.ToRenderLocal(nodeWorld);
            var sp = cam.WorldToScreenPoint(new Vector3((float)local.X, (float)local.Y, (float)local.Z));
            if (sp.z > 0f)
            {
                float x = sp.x, y = Screen.height - sp.y;
                GUI.DrawTexture(new Rect(x - 7f, y - 7f, 14f, 14f), _cyan);
                GUI.Label(new Rect(x + 12f, y - 9f, 240f, 20f), txt);
            }
            else
            {
                GUI.Label(new Rect(Screen.width / 2f - 120f, 44f, 260f, 20f), $"{txt}  (derrière)");
            }
        }

        // Burn guidance (NAV-6/7): where to point the nose to execute the node,
        // how long the burn lasts, when to ignite (centred on the node time), and
        // the Δv still to deliver. Presentation over replicated state — the crew
        // steers and throttles by hand (Art. 5); this is not an autopilot.
        private void DrawBurnGuidance(VesselId id)
        {
            if (!_c.Peer.TryGetManeuverNode(id, out var node)) { _burnNodeTime = double.NaN; return; }
            if (!TryLiveOrbit(id, out var orbit, out _)) return;

            // Burn direction: rebuild the node's prograde/normal/radial frame at
            // node time (identical to ManeuverNode.Apply) and compose the Δv.
            Vector3d pos, vel;
            try { (pos, vel) = KeplerPropagator.StateAt(orbit, node.GameTime, _c.SeedBodies); }
            catch (System.NotSupportedException) { return; }
            var prograde = vel.Normalized();
            var normal = Vector3d.Cross(pos, vel).Normalized();
            var radial = Vector3d.Cross(normal, prograde);
            var burn = prograde * node.ProgradeMps + normal * node.NormalMps + radial * node.RadialOutMps;
            if (burn.LengthSquared < 1e-6) return; // zero-Δv node: nothing to aim at
            var burnDir = burn.Normalized();

            // Screen reticle: a point far along the burn direction, projected
            // through the flight camera. Align the nose onto it to be on-target.
            var burnU = new Vector3((float)burnDir.X, (float)burnDir.Y, (float)burnDir.Z);
            var noseU = ToUnity(_c.Flight.ControlledState.Orientation) * Vector3.up;
            float align = Vector3.Angle(noseU, burnU);

            var cam = Camera.main;
            if (cam != null)
            {
                var aimWorld = _c.Flight.ControlledState.Position + burnDir * 1_000_000.0;
                var local = _c.Flight.ToRenderLocal(aimWorld);
                var sp = cam.WorldToScreenPoint(new Vector3((float)local.X, (float)local.Y, (float)local.Z));
                if (sp.z > 0f)
                {
                    float x = sp.x, y = Screen.height - sp.y;
                    // Amber ring reticle (distinct from the cyan NODE marker).
                    GUI.DrawTexture(new Rect(x - 10f, y - 2f, 20f, 4f), _amber);
                    GUI.DrawTexture(new Rect(x - 2f, y - 10f, 4f, 20f), _amber);
                    GUI.Label(new Rect(x + 12f, y - 9f, 120f, 20f), "BURN");
                }
                else
                    GUI.Label(new Rect(Screen.width / 2f - 120f, 64f, 260f, 20f), "BURN dir (derrière)");
            }

            // Timing + Δv remaining from replicated propulsion telemetry.
            var r = new Rect(Screen.width - 260, Screen.height - 576, 250, 118);
            GUILayout.BeginArea(r, GUI.skin.box);
            GUILayout.Label("== BURN ==");
            GUILayout.Label($"align    : {align:F0}°");

            double now = _c.Flight.ServerGameTime;
            double dv = node.TotalDvMps;
            if (_c.Peer.TryGetPropulsion(id, out var p) && p.ThrustNewtons > 0.0 && p.IspSeconds > 0.0 && p.MassKg > 0.0)
            {
                double ve = p.IspSeconds * G0;
                double tBurn = (p.MassKg * ve / p.ThrustNewtons) * (1.0 - System.Math.Exp(-dv / ve));
                double ignition = node.GameTime - tBurn / 2.0;
                double burnEnd = node.GameTime + tBurn / 2.0;
                bool burning = now >= ignition && now <= burnEnd;

                // Capture the mass at ignition (once per node) so Δv delivered =
                // ve·ln(m₀/m_now) reads as a decreasing remainder while burning.
                if (_burnNodeTime != node.GameTime) { _burnNodeTime = node.GameTime; _burnIgnitionMassKg = 0.0; }
                double dvRemaining = dv;
                if (now >= ignition)
                {
                    if (_burnIgnitionMassKg <= 0.0) _burnIgnitionMassKg = p.MassKg;
                    double delivered = ve * System.Math.Log(_burnIgnitionMassKg / System.Math.Max(1.0, p.MassKg));
                    dvRemaining = System.Math.Max(0.0, dv - delivered);
                }

                GUILayout.Label($"duration : {FmtTime(tBurn)}");
                if (now > burnEnd) GUILayout.Label("phase    : complete");
                else if (burning) GUILayout.Label($"BURN NOW : T+{FmtTime(now - ignition)}");
                else GUILayout.Label($"ignite in: {FmtTime(ignition - now)}");
                GUILayout.Label($"Δv rem   : {dvRemaining:F0} m/s");
            }
            else
            {
                GUILayout.Label("duration : — (no thrust)");
                GUILayout.Label($"ignite in: {FmtTime(node.GameTime - now)}");
                GUILayout.Label($"Δv plan  : {dv:F0} m/s");
            }
            GUILayout.EndArea();
        }

        // The controlled vessel's live orbit around its SOI parent + that
        // parent's world position, from the replicated state vector.
        private bool TryLiveOrbit(VesselId id, out Orbit orbit, out Vector3d parentPos)
        {
            orbit = default!; parentPos = Vector3d.Zero;
            var reg = _c.SeedBodies;
            if (reg == null || !_c.Peer.World.Vessels.TryGetValue(id, out var hv)) return false;
            var parent = hv.Orbit.ParentBody;
            if (!reg.TryGet(parent, out var body)) return false;

            double t = _c.Flight.ServerGameTime;
            parentPos = reg.WorldPositionOf(parent, t);
            var parentVel = ParentWorldVelocity(reg, parent, t);
            try
            {
                orbit = StateVectorToOrbit.Convert(
                    _c.Flight.ControlledState.Position - parentPos,
                    _c.Flight.ControlledState.Velocity - parentVel,
                    body.GravParameterMu, t, parent);
                return true;
            }
            catch (System.NotSupportedException) { return false; }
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
