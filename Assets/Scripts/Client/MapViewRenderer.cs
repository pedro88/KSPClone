#nullable enable annotations

using System.Collections.Generic;
using UnityEngine;
using KSPClone.SimCore;
using KSPClone.Navigation;

namespace KSPClone.Client
{
    /// <summary>
    /// Map view: draws every body's orbit, the bodies themselves, the active
    /// vessel's predicted trajectory (patched conics, colour per SOI segment)
    /// and its manoeuvre-node preview. World metres are far beyond float, so
    /// the map lives in its own scaled space: 1 Unity unit = <see cref="MetersPerUnit"/>,
    /// centred on <see cref="focusBody"/> — pan/zoom only rescales, camera never
    /// leaves the origin neighbourhood (float-safe by construction).
    ///
    /// Pure presentation: all math comes from KSPClone.Navigation. Redraws are
    /// event/interval driven, not per-frame — orbits barely move at map scale.
    /// </summary>
    public sealed class MapViewRenderer : MonoBehaviour
    {
        // Dedicated layer so the map camera renders ONLY the map rig, never the
        // flight scene (capsule, ground plane, dust) that shares the scene.
        public const int MapLayer = 30;

        [SerializeField] private double metersPerUnit = 1e8;
        [SerializeField] private float lineWidth = 0.02f;
        [SerializeField] private float redrawIntervalSeconds = 1.0f;

        private static readonly Color OrbitColor = new(0.45f, 0.55f, 0.70f, 0.8f);
        private static readonly Color[] SegmentColors =
        {
            new(0.35f, 0.85f, 0.45f), // current conic: green
            new(0.95f, 0.75f, 0.25f), // after 1st transition: amber
            new(0.90f, 0.40f, 0.30f), // after 2nd: red
            new(0.70f, 0.45f, 0.90f), // after 3rd: violet
        };

        private BodyRegistry? _registry;
        private CelestialBodyId _focusBody = CelestialBodyId.Root;
        private Orbit? _vesselOrbit;
        private ManeuverNode? _plannedNode;
        private CelestialBodyId? _target;
        private System.Func<double>? _gameTimeNow;

        private readonly List<GameObject> _rig = new();
        // Body id -> map-local position of its dot this redraw, for screen-space picking.
        private readonly Dictionary<CelestialBodyId, Vector3> _bodyLocal = new();
        private float _sinceRedraw;

        public void Bind(BodyRegistry registry, System.Func<double> gameTimeNow)
        { _registry = registry; _gameTimeNow = gameTimeNow; Redraw(); }

        public void SetFocus(CelestialBodyId body) { _focusBody = body; Redraw(); }
        public void SetVesselOrbit(Orbit? orbit) { _vesselOrbit = orbit; Redraw(); }
        public void SetManeuverNode(ManeuverNode? node) { _plannedNode = node; Redraw(); }
        /// <summary>Highlight a selected destination body (null clears it).</summary>
        public void SetTarget(CelestialBodyId? body) { _target = body; Redraw(); }

        /// <summary>Pick the body whose dot is nearest <paramref name="screen"/>
        /// (Unity screen coords) within <paramref name="pixelRadius"/>; false if none.</summary>
        public bool TryPickBody(Camera cam, Vector2 screen, out CelestialBodyId body, float pixelRadius = 40f)
        {
            body = default;
            float best = pixelRadius;
            bool found = false;
            foreach (var kv in _bodyLocal)
            {
                var sp = cam.WorldToScreenPoint(transform.TransformPoint(kv.Value));
                if (sp.z <= 0f) continue; // behind the camera
                float d = Vector2.Distance(new Vector2(sp.x, sp.y), screen);
                if (d < best) { best = d; body = kv.Key; found = true; }
            }
            return found;
        }

        /// <summary>Map scale (world metres per Unity unit) and a redraw. Set by
        /// the host to frame the focus body's neighbourhood (M6-T05).</summary>
        public void SetScale(double metersPerUnitValue) { metersPerUnit = metersPerUnitValue; Redraw(); }
        public double MetersPerUnit => metersPerUnit;

        private void Update()
        {
            _sinceRedraw += Time.deltaTime;
            if (_sinceRedraw >= redrawIntervalSeconds) Redraw();
        }

        private void Redraw()
        {
            _sinceRedraw = 0f;
            if (_registry is null || _gameTimeNow is null) return;
            Clear();
            _bodyLocal.Clear();
            double now = _gameTimeNow();
            var focusPos = _registry.WorldPositionOf(_focusBody, now);

            foreach (var body in _registry.Bodies.Values)
            {
                // Body dot (min size so moons stay visible at planet zoom).
                var dot = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                dot.name = $"Map_{body.Id}";
                dot.transform.SetParent(transform, false);
                var local = ToMap(_registry.WorldPositionOf(body.Id, now), focusPos);
                dot.transform.localPosition = local;
                dot.transform.localScale = Vector3.one * Mathf.Max(0.06f, (float)(body.SoiRadius * 0.02 / metersPerUnit));
                _rig.Add(dot);
                _bodyLocal[body.Id] = local;

                // Selected destination: a larger amber halo so it stands out.
                if (_target == body.Id)
                {
                    var ring = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    ring.name = $"Map_Target_{body.Id}";
                    Object.Destroy(ring.GetComponent<Collider>());
                    ring.transform.SetParent(transform, false);
                    ring.transform.localPosition = local;
                    ring.transform.localScale = Vector3.one * 0.3f;
                    ring.GetComponent<Renderer>().material.color = new Color(0.95f, 0.7f, 0.2f, 1f);
                    _rig.Add(ring);
                }

                // Orbit line in the parent's frame, offset by the parent's world position.
                if (body.OrbitAroundParent is not Orbit orbit || orbit.Eccentricity >= 1.0) continue;
                var parentPos = _registry.WorldPositionOf(orbit.ParentBody, now);
                DrawPolyline(OrbitSampler.SampleClosed(orbit, _registry), parentPos, focusPos, OrbitColor, $"Orbit_{body.Id}");
            }

            if (_vesselOrbit is Orbit vo)
                DrawPrediction(vo, now, focusPos, "Vessel");

            // Ascending / descending nodes of the vessel's orbit (NAV-8): where it
            // crosses its parent's reference plane — plane-change planning aids.
            if (_vesselOrbit is Orbit voN && OrbitNodes.HasDistinctNodes(voN))
            {
                try
                {
                    var nodeParent = _registry.WorldPositionOf(voN.ParentBody, now);
                    var (an, dn) = OrbitNodes.NodePositions(voN, _registry);
                    AddMarker(an + nodeParent, focusPos, 0.06f, new Color(0.4f, 0.8f, 1f), "Map_AscendingNode");
                    AddMarker(dn + nodeParent, focusPos, 0.06f, new Color(1f, 0.5f, 0.7f), "Map_DescendingNode");
                }
                catch (System.NotSupportedException) { /* hyperbolic segment: no nodes drawn */ }
            }

            if (_plannedNode is ManeuverNode node && _vesselOrbit is Orbit current)
            {
                // A large burn can push the post-burn conic hyperbolic;
                // StateVectorToOrbit is elliptic-only and throws. Draw the node
                // marker regardless, but skip the post-burn trajectory in that
                // case rather than letting the whole map redraw abort.
                try
                {
                    var post = node.Apply(current, _registry);
                    DrawPrediction(post, node.GameTime, focusPos, "Node", dashed: true);
                }
                catch (System.NotSupportedException) { /* hyperbolic post-burn: no elliptic preview */ }

                var (nodePos, _) = KeplerPropagator.StateAt(current, node.GameTime, _registry);
                var parentPos = _registry.WorldPositionOf(current.ParentBody, now);
                var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                marker.name = "Map_ManeuverNode";
                marker.transform.SetParent(transform, false);
                marker.transform.localPosition = ToMap(nodePos + parentPos, focusPos);
                marker.transform.localScale = Vector3.one * 0.08f;
                marker.GetComponent<Renderer>().material.color = Color.cyan;
                _rig.Add(marker);
            }

            // Confine everything to the map layer so only the map camera sees it.
            foreach (var go in _rig) go.layer = MapLayer;
        }

        private void DrawPrediction(Orbit start, double from, Vector3d focusPos, string tag, bool dashed = false)
        {
            var segments = TrajectoryPredictor.Predict(start, _registry!, from, horizonSeconds: 14 * 21600.0);
            for (int i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var parentPos = _registry!.WorldPositionOf(seg.Orbit.ParentBody, _gameTimeNow!());
                var pts = SampleSegment(seg);
                var color = SegmentColors[Mathf.Min(i, SegmentColors.Length - 1)];
                if (dashed) color.a = 0.5f;
                DrawPolyline(pts, parentPos, focusPos, color, $"Pred_{tag}_{i}");

                if (seg.End == SegmentEnd.SoiEntry && seg.EnteredBody is CelestialBodyId entered)
                {
                    var (p, _) = KeplerPropagator.StateAt(seg.Orbit, seg.EndTime, _registry);
                    var m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                    m.name = $"Map_Encounter_{entered}";
                    m.transform.SetParent(transform, false);
                    m.transform.localPosition = ToMap(p + parentPos, focusPos);
                    m.transform.localScale = Vector3.one * 0.07f;
                    m.GetComponent<Renderer>().material.color = SegmentColors[Mathf.Min(i + 1, SegmentColors.Length - 1)];
                    _rig.Add(m);
                }
            }
        }

        private Vector3d[] SampleSegment(ConicSegment seg, int samples = 64)
        {
            var pts = new Vector3d[samples + 1];
            for (int i = 0; i <= samples; i++)
            {
                double t = seg.StartTime + (seg.EndTime - seg.StartTime) * i / samples;
                var (p, _) = KeplerPropagator.StateAt(seg.Orbit, t, _registry!);
                pts[i] = p;
            }
            return pts;
        }

        private void DrawPolyline(Vector3d[] pts, Vector3d parentWorld, Vector3d focusPos, Color color, string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.widthMultiplier = lineWidth;
            lr.material = new Material(Shader.Find("Sprites/Default"));
            lr.startColor = lr.endColor = color;
            lr.positionCount = pts.Length;
            for (int i = 0; i < pts.Length; i++)
                lr.SetPosition(i, ToMap(pts[i] + parentWorld, focusPos));
            _rig.Add(go);
        }

        // A small colliderless sphere marker on the map layer at a world position.
        private void AddMarker(Vector3d world, Vector3d focusPos, float scale, Color color, string name)
        {
            var m = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            m.name = name;
            Object.Destroy(m.GetComponent<Collider>());
            m.transform.SetParent(transform, false);
            m.transform.localPosition = ToMap(world, focusPos);
            m.transform.localScale = Vector3.one * scale;
            m.GetComponent<Renderer>().material.color = color;
            _rig.Add(m);
        }

        private Vector3 ToMap(Vector3d world, Vector3d focus)
        {
            var rel = (world - focus) * (1.0 / metersPerUnit);
            return new Vector3((float)rel.X, (float)rel.Y, (float)rel.Z);
        }

        private void Clear()
        {
            foreach (var go in _rig) Destroy(go);
            _rig.Clear();
        }
    }
}
