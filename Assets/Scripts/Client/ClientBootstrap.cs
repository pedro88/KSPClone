using UnityEngine;
using KSPClone.Net;
using KSPClone.SimCore;
using KSPClone.Construction;
using KSPClone.Navigation;

namespace KSPClone.Client
{
    /// <summary>
    /// Unity host for a player's client. Opens a LiteNetLib UDP connection,
    /// occupies the Pilot station of the first vessel it learns about, and runs
    /// the M1 flight loop (M1-T24): read input → predict locally same-frame →
    /// send to the authoritative server → reconcile against snapshots. Other
    /// vessels are interpolated. The server is the sole authority (NET-1); local
    /// prediction only hides input latency (NET-2).
    /// </summary>
    public sealed class ClientBootstrap : MonoBehaviour
    {
        [SerializeField] private string _host = "127.0.0.1";
        [SerializeField] private int _port = 9050;
        [SerializeField] private float _attitudeRateRadPerSec = 0.5f;
        [SerializeField] private float _throttleRatePerSec = 1.0f; // full-range ramp in ~1 s
        private float _throttle;                                   // persistent analog throttle [0..1]

        public ClientNetPeer Peer { get; private set; }
        // Predictor thrust accel roughly matches the demo launch engine's
        // full-throttle net liftoff (~30 m/s² = 200 kN / 5 t − g); keeps
        // prediction close to the server so reconciliation barely corrects.
        public ClientFlightModel Flight { get; } = new(new TrivialPredictionStep(thrustAccel: 30.0));
        public ClientVabModel Vab { get; private set; } // VAB (M3): shared Design editing + launch
        public bool VabOpen { get; private set; }       // toggled by B; shared by the overlay + 3D preview
        private VabPreview _vabPreview;

        private LiteNetLibClientTransport _transport;
        private ClientNetPeer _peer;
        private ClientWorldRenderer _renderer;
        private CelestialSkyboxRenderer _skybox;
        // Star-system bodies, loaded once client-side from the same content
        // file the server boots on (StreamingAssets). Bodies never change
        // during a session, so we don't rebuild the registry every frame.
        // (Future: serialise the body set in the handshake instead of both
        // sides reading the file — PERSIST-3.)
        private BodyRegistry _seedBodies;
        private CelestialBodyId _starBody = CelestialBodyId.Root; // lit host of the system
        public BodyRegistry SeedBodies => _seedBodies; // read-only, for the nav HUD
        public float Throttle => _lastThrottle;        // commanded throttle [0..1], for the cockpit HUD
        public bool CockpitView => _renderer != null && _renderer.Mode == ClientWorldRenderer.CamMode.Cockpit;
        private float _lastThrottle;
        private Vector3 _lastAttitude;

        // Map view (M6-T05): a dormant MapViewRenderer + a dedicated orthographic
        // camera, toggled by M. The map is a read-only presentation of
        // authoritative state (orbits + the replicated maneuver node); framing/
        // zoom are first-cut and meant to be tuned in-editor.
        public bool MapOpen { get; private set; }
        private MapViewRenderer _map;
        private Camera _mapCamera;
        private Camera _flightCamera;
        private float _mapFeedTimer;
        private readonly ClientNavModel _nav = new(); // maneuver-node draft (M6-T06)
        // Map world scale (metres per unit) driven by the zoom wheel: small =
        // see the vessel's orbit, large = see the whole system. Camera rotates
        // via right-drag. Left-click selects a destination body.
        private double _mapMetersPerUnit = 1e6;
        private float _mapYaw, _mapPitch;
        private CelestialBodyId? _navTarget;
        // Warp control (WH-T01): a selectable on-rails-useful rate ladder. The
        // old dev stub offered a single fixed x1000, far too slow to visibly move
        // week/month-period bodies. `,`/`.` step down/up like KSP.
        private static readonly double[] WarpLadder = { 5, 50, 1000, 100_000, 1_000_000 };
        private int _warpLadderIndex = 2; // default x1000
        private double SelectedWarpRate => WarpLadder[_warpLadderIndex];

        // Start (not Awake): if the server lives in the same scene, its Awake
        // has already started the listener by the time we connect here.
        private void Start()
        {
            _transport = new LiteNetLibClientTransport();
            Peer = new ClientNetPeer(_transport);
            Peer.HandshakeReceived += OnHandshake;
            Peer.SnapshotReceived += Flight.OnSnapshotBundle;
            _flightCamera = Camera.main;
            _renderer = new ClientWorldRenderer(_flightCamera != null ? _flightCamera.transform : null);
            _skybox = new CelestialSkyboxRenderer(_flightCamera != null ? _flightCamera.transform : null);
            var system = StarSystemLoader.LoadFromFile(System.IO.Path.Combine(
                Application.streamingAssetsPath, StarSystemLoader.ContentFileName));
            _seedBodies = system.Registry;
            Vab = new ClientVabModel(Peer);
            _vabPreview = new VabPreview();
            Peer.DesignLaunchedReceived += OnDesignLaunched;
            if (GetComponent<CockpitHud>() == null) gameObject.AddComponent<CockpitHud>(); // flight instruments
            if (GetComponent<VoiceComms>() == null) gameObject.AddComponent<VoiceComms>(); // in-game voice (push-to-talk T)
            _transport.Connect(_host, _port);
            Debug.Log($"[client] connecting to {_host}:{_port}");
        }

        // The VAB launched our Design → take control of the new vessel and occupy
        // its Pilot (promotes it; it settles on the M2.5 pad).
        private void OnDesignLaunched(DesignLaunchedMessage m)
        {
            VabOpen = false;    // launching drops you into flight — close the build
                                // screen so pilot input (and the thrust plume) live again
            _renderer?.Clear(); // re-pin the ground pad to the new craft
            // Switch local control to the new craft. Occupying its Pilot is a
            // hot-swap: the server's ControlRegistry.Occupy vacates our previous
            // seat (the seed vessel) first, so we never actually hold two Pilot
            // seats (CREW-3, one player one station).
            Flight.Control(m.VesselId);
            Peer.OccupyStation(m.VesselId, Station.Pilot);
            // Render the launched craft as its assembled parts (M3 modelling).
            if (Vab?.Replica != null)
                _renderer?.SetControlledCraft(m.VesselId, PartLayout.Compute(Vab.Replica.Tree, Vab.Catalog));
            Debug.Log($"[client] launched design {m.DesignId} → vessel {m.VesselId}; taking control");
        }

        private void OnHandshake(WorldHandshakeMessage handshake)
        {
            Vab?.Join(); // start editing the shared demo Design
            if (handshake.Vessels.Count == 0) return;
            // Slice convention: take control of the first vessel (ADR-0016).
            var target = handshake.Vessels[0].Id;
            Flight.Control(target);
            Peer.OccupyStation(target, Station.Pilot);
            Debug.Log($"[client] occupying Pilot of vessel {target}");
        }

        private void Update()
        {
            Peer?.Poll();

            // Map view (M6-T05): toggle with M. While open it is the screen —
            // swallow pilot input (a node draft is a local preview until committed,
            // Art. 7 / NAV-2). Re-feed a couple of times a second so a node another
            // client commits shows up.
            if (Input.GetKeyDown(KeyCode.M)) ToggleMap();
            if (MapOpen)
            {
                // Scroll zooms the WORLD scale (metres/unit), so it spans the
                // vessel's orbit (close) to the whole star system (far) — the
                // planets come into view as you zoom out.
                float scroll = Input.mouseScrollDelta.y;
                if (scroll != 0f)
                {
                    _mapMetersPerUnit = System.Math.Clamp(
                        _mapMetersPerUnit * System.Math.Pow(0.8, scroll), 1e2, 5e10);
                    FeedMap();
                }
                // Right-drag orbits the map camera around the focus.
                if (Input.GetMouseButton(1))
                {
                    _mapYaw += Input.GetAxis("Mouse X") * 4f;
                    _mapPitch = Mathf.Clamp(_mapPitch - Input.GetAxis("Mouse Y") * 4f, -89f, 89f);
                }
                UpdateMapCamera();
                // ,/. step the warp-rate ladder down/up (KSP-style).
                if (Input.GetKeyDown(KeyCode.Comma)) _warpLadderIndex = System.Math.Max(0, _warpLadderIndex - 1);
                if (Input.GetKeyDown(KeyCode.Period)) _warpLadderIndex = System.Math.Min(WarpLadder.Length - 1, _warpLadderIndex + 1);
                // Left-click selects a destination body for transfer planning.
                if (Input.GetMouseButtonDown(0) && _map != null && _mapCamera != null &&
                    _map.TryPickBody(_mapCamera, Input.mousePosition, out var picked))
                {
                    _navTarget = picked;
                    FeedMap();
                }

                _mapFeedTimer += Time.unscaledDeltaTime;
                if (_mapFeedTimer >= 0.5f) { _mapFeedTimer = 0f; FeedMap(); }
                return;
            }

            if (Input.GetKeyDown(KeyCode.B)) VabOpen = !VabOpen;
            // Design-time and flight-time are separate (Constitution Art. 7):
            // while the VAB screen is up, swallow pilot input so build keys
            // (WASD/Q/E/throttle) don't fly the vessel behind the editor.
            if (VabOpen) return;
            if (Flight.ControlledVesselId is null) return;

            // V toggles cockpit (nose) ↔ exterior orbit camera (presentation only).
            if (Input.GetKeyDown(KeyCode.V)) _renderer?.ToggleMode();

            // Space fires the next stage (PHYS-8). Server checks Engineer authority;
            // in the solo demo the pilot covers the vacant Engineer console.
            if (Input.GetKeyDown(KeyCode.Space)) Peer.Stage(Flight.ControlledVesselId.Value);

            // Analog throttle (KSP-style): Shift ramps up, Ctrl down, X cuts to
            // zero, Z jumps to full. Persists between frames so you can set a
            // partial burn instead of the old all-or-nothing hold.
            if (Input.GetKeyDown(KeyCode.X)) _throttle = 0f;
            else if (Input.GetKeyDown(KeyCode.Z)) _throttle = 1f;
            else
            {
                float d = (Input.GetKey(KeyCode.LeftShift) ? 1f : 0f)
                        - (Input.GetKey(KeyCode.LeftControl) ? 1f : 0f);
                _throttle = Mathf.Clamp01(_throttle + d * _throttleRatePerSec * Time.unscaledDeltaTime);
            }
            float throttle = _throttle;
            _lastThrottle = throttle;
            float pitch = Input.GetAxis("Vertical") * _attitudeRateRadPerSec;
            float yaw = Input.GetAxis("Horizontal") * _attitudeRateRadPerSec;
            float roll = ((Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f)) * _attitudeRateRadPerSec;

            _lastAttitude = new Vector3(pitch, yaw, roll);

            var msg = Flight.CaptureInput(throttle, pitch, yaw, roll);
            if (msg.HasValue) Peer.SendPilotInput(msg.Value);
        }

        // --- Map view (M6-T05) ---

        private void ToggleMap()
        {
            MapOpen = !MapOpen;
            EnsureMap();
            _mapCamera.gameObject.SetActive(MapOpen);
            if (_flightCamera != null) _flightCamera.enabled = !MapOpen;
            if (MapOpen)
            {
                // Frame the vessel's orbit on open (apoapsis ~ a few units); zoom
                // out from there reveals the moons and planets.
                if (Flight.ControlledVesselId is VesselId id &&
                    Peer.World.Vessels.TryGetValue(id, out var hv) &&
                    LiveOrbit(id, hv.Orbit.ParentBody) is Orbit o)
                    _mapMetersPerUnit = System.Math.Max(1e3, o.SemiMajorAxis * (1 + o.Eccentricity) / 4.0);

                _mapFeedTimer = 0f;
                UpdateMapCamera();
                FeedMap();
            }
        }

        private void EnsureMap()
        {
            if (_map != null) return;
            var rig = new GameObject("MapView");
            _map = rig.AddComponent<MapViewRenderer>();
            _map.Bind(_seedBodies, () => Flight.ServerGameTime);

            var camGo = new GameObject("MapCamera");
            _mapCamera = camGo.AddComponent<Camera>();
            _mapCamera.orthographic = true;
            _mapCamera.orthographicSize = 6f;
            _mapCamera.cullingMask = 1 << MapViewRenderer.MapLayer; // only the map rig, not the flight scene
            _mapCamera.clearFlags = CameraClearFlags.SolidColor;
            _mapCamera.backgroundColor = new Color(0.02f, 0.03f, 0.05f);
            // Look down +Z at the map plane (orbits sit near the XY plane, i≈0).
            _mapCamera.transform.position = new Vector3(0f, 0f, -1000f);
            _mapCamera.transform.rotation = Quaternion.identity;
            _mapCamera.nearClipPlane = 0.01f;
            _mapCamera.farClipPlane = 5000f;
            camGo.SetActive(false);

            // Keep the map rig out of the flight camera (the objects persist in
            // the scene on the map layer even after the map is closed).
            if (_flightCamera != null) _flightCamera.cullingMask &= ~(1 << MapViewRenderer.MapLayer);
        }

        // Feed the map from authoritative state: focus the controlled vessel's
        // SOI parent, draw its LIVE orbit (recovered from the replicated state
        // vector, not the stale handshake elements — the handshake orbit is the
        // spawn pose and never tracks a flown/active vessel) and the maneuver
        // node. Scale = parent radius per unit; the scroll wheel zooms.
        private void FeedMap()
        {
            if (_map == null) return;
            var focus = _starBody;
            Orbit? vesselOrbit = null;

            var nodes = new System.Collections.Generic.List<ManeuverNode>();
            if (Flight.ControlledVesselId is VesselId id &&
                Peer.World.Vessels.TryGetValue(id, out var hv))
            {
                focus = hv.Orbit.ParentBody;
                vesselOrbit = LiveOrbit(id, hv.Orbit.ParentBody) ?? hv.Orbit;

                // The committed plan (replicated) + the local draft being edited,
                // previewed together until the draft is added (Art. 7 / NAV-2).
                nodes.AddRange(Peer.ManeuverPlanOf(id));
                if (_nav.HasDraft) nodes.Add(_nav.Build(Flight.ServerGameTime));
                nodes.Sort((a, b) => a.GameTime.CompareTo(b.GameTime));
            }

            _map.SetScale(_mapMetersPerUnit); // world scale from the zoom wheel
            _map.SetFocus(focus);
            _map.SetVesselOrbit(vesselOrbit);
            _map.SetManeuverNodes(nodes);
            _map.SetTarget(_navTarget);
        }

        // Orbit the orthographic map camera around the focus (at the rig origin).
        private void UpdateMapCamera()
        {
            if (_mapCamera == null) return;
            var rot = Quaternion.Euler(_mapPitch, _mapYaw, 0f);
            _mapCamera.transform.SetPositionAndRotation(rot * new Vector3(0f, 0f, -1000f), rot);
        }

        // Recover the controlled vessel's live orbit around its SOI parent from
        // the predicted world state (same inputs as the cockpit orbit readout),
        // so the map tracks the flown trajectory. Null if not yet positioned or
        // the state is hyperbolic (StateVectorToOrbit is elliptic-only).
        private Orbit? LiveOrbit(VesselId id, CelestialBodyId parent)
        {
            var pos = Flight.ControlledState.Position;
            if (pos.LengthSquared < 1.0) return null;
            if (!_seedBodies.TryGet(parent, out var body)) return null;

            double t = Flight.ServerGameTime;
            var parentPos = _seedBodies.WorldPositionOf(parent, t);
            var parentVel = Vector3d.Zero;
            if (body.OrbitAroundParent is Orbit po)
            {
                var (_, _, _, wv) = KeplerPropagator.WorldFrameStateAt(po, t, _seedBodies);
                parentVel = wv;
            }
            try
            {
                return StateVectorToOrbit.Convert(
                    pos - parentPos, Flight.ControlledState.Velocity - parentVel,
                    body.GravParameterMu, t, parent);
            }
            catch (System.NotSupportedException) { return null; }
        }

        // Node editor overlay (M6-T06). Shown only while the map is open. The
        // draft is client-local (Art. 7); Commit sends it to the server, which
        // enforces the Navigator gate (NAV-2) and replicates the accepted node
        // back. Committing requires the Navigator seat — a solo player can take
        // it here, plan, then re-take Pilot to fly the burn (CREW-2 hot-swap).
        private void OnGUI()
        {
            if (!MapOpen || Flight.ControlledVesselId is not VesselId id) return;

            const float w = 270f;
            GUILayout.BeginArea(new Rect(12, 12, w, 660), GUI.skin.box);
            GUILayout.Label("<b>MAP</b>  <i>scroll=zoom, right-drag=rotate, click a body=destination</i>");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Take Navigator")) Peer.OccupyStation(id, Station.Navigator);
            if (GUILayout.Button("Take Pilot")) Peer.OccupyStation(id, Station.Pilot);
            GUILayout.EndHorizontal();

            double now = Flight.ServerGameTime;
            DrawWarpControls(now);
            DrawOrbitInfo(id);
            GUILayout.Label($"T-{_nav.LeadSeconds:F0} s   Δv {_nav.TotalDvMps:F1} m/s");
            GUILayout.Label($"prograde {_nav.ProgradeMps:F0}  normal {_nav.NormalMps:F0}  radial {_nav.RadialOutMps:F0}");

            AxisRow("Prograde", d => _nav.Nudge(d, 0, 0, 0));
            AxisRow("Normal", d => _nav.Nudge(0, d, 0, 0));
            AxisRow("Radial", d => _nav.Nudge(0, 0, d, 0));

            GUILayout.BeginHorizontal();
            GUILayout.Label("Time", GUILayout.Width(70));
            if (GUILayout.Button("-60s")) _nav.Nudge(0, 0, 0, -60);
            if (GUILayout.Button("+60s")) _nav.Nudge(0, 0, 0, 60);
            if (GUILayout.Button("+600s")) _nav.Nudge(0, 0, 0, 600);
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.Label($"plan: {Peer.ManeuverPlanOf(id).Count} node(s)");
            GUILayout.BeginHorizontal();
            // Append the draft to the committed plan (node chaining, NAV-1).
            if (GUILayout.Button("ADD NODE") && _nav.HasDraft)
            {
                var plan = new System.Collections.Generic.List<ManeuverNode>(Peer.ManeuverPlanOf(id)) { _nav.Build(now) };
                Peer.SetManeuverNodes(id, plan);
                _nav.Clear();
            }
            if (GUILayout.Button("CLEAR PLAN"))
            {
                _nav.Clear();
                Peer.SetManeuverNodes(id, System.Array.Empty<ManeuverNode>()); // clear the authoritative plan
            }
            GUILayout.EndHorizontal();

            DrawTransferPanel(id, now);

            GUILayout.Label("<i>M to close. Δv steps: ±10 / ±1 m/s.</i>");
            GUILayout.EndArea();

            // Live-preview the draft — once per frame (OnGUI fires several times).
            if (Event.current.type == EventType.Repaint) FeedMap();
        }

        // Destination + Hohmann transfer readout (click a body on the map to set
        // it). Plans origin(vessel's SOI body) -> target when they share a parent
        // (e.g. two planets around the star), and can seed the maneuver-node
        // draft from the plan (a planning aid — an approximate ejection burn).
        private void DrawTransferPanel(VesselId id, double now)
        {
            GUILayout.Space(6);
            if (_navTarget is not CelestialBodyId dst)
            {
                GUILayout.Label("dest: — (click a body)");
                return;
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label($"dest: {dst}");
            if (GUILayout.Button("clear dest")) { _navTarget = null; return; }
            GUILayout.EndHorizontal();

            if (!Peer.World.Vessels.TryGetValue(id, out var hv)) return;
            var origin = hv.Orbit.ParentBody;
            if (!_seedBodies.TryGet(origin, out var ob) || !_seedBodies.TryGet(dst, out var db)
                || ob.ParentId is not CelestialBodyId cp || db.ParentId != cp || dst == origin)
            {
                GUILayout.Label("<i>pick a sibling of your SOI body (same parent)</i>");
                return;
            }

            var plan = TransferPlanner.Plan(origin, dst, cp, _seedBodies, now);
            // The heliocentric departure Δv is v∞; the real burn is the ejection
            // burn from the vessel's parking orbit around `origin` (NAV-9).
            var parking = LiveOrbit(id, origin) ?? hv.Orbit;
            var ej = EjectionPlanner.FromParkingOrbit(parking, plan.DepartureDvMps, _seedBodies);
            GUILayout.Label($"v∞ {plan.DepartureDvMps:F0}  eject Δv {ej.DvMps:F0} m/s");
            GUILayout.Label($"eject angle {ej.EjectionAngleRad * Mathf.Rad2Deg:F0}°   arr {plan.ArrivalDvMps:F0} m/s");
            GUILayout.Label($"transfer {plan.TransferTimeSeconds / 86400.0:F1} d   window in {(plan.NextWindowGameTime - now) / 86400.0:F1} d");
            if (GUILayout.Button("Plan ejection burn @ window"))
                _nav.SetDraft(plan.NextWindowGameTime - now, ej.DvMps);
        }

        // Mission clock + warp state + rate ladder (WH-T01). The clock makes it
        // obvious whether time is advancing at all; the ladder replaces the fixed
        // x1000 dev stub with rates high enough to visibly move the planets.
        private void DrawWarpControls(double now)
        {
            GUILayout.Space(4);
            bool warping = Flight.WarpRate > 1.0001;
            GUILayout.Label($"clock : {FmtClock(now)}");
            GUILayout.Label(warping
                ? $"<color=#7fdfff>WARP  x{Flight.WarpRate:0} ACTIVE</color>"
                : "warp  : idle (x1)");

            GUILayout.BeginHorizontal();
            GUILayout.Label("rate", GUILayout.Width(40));
            if (GUILayout.Button("<", GUILayout.Width(24))) _warpLadderIndex = System.Math.Max(0, _warpLadderIndex - 1);
            GUILayout.Label($"x{SelectedWarpRate:0}", GUILayout.Width(90));
            if (GUILayout.Button(">", GUILayout.Width(24))) _warpLadderIndex = System.Math.Min(WarpLadder.Length - 1, _warpLadderIndex + 1);
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            // >4× is on-rails; the ladder starts at x5 so every entry is on-rails.
            if (GUILayout.Button("Warp"))
                Peer.RequestWarp(SelectedWarpRate, SelectedWarpRate <= WarpPolicy.PhysicsWarpMaxMultiplier ? WarpKind.Physics : WarpKind.OnRails);
            if (GUILayout.Button("Approve")) Peer.ApproveWarp();
            if (GUILayout.Button("Stop")) Peer.StopWarp();
            GUILayout.EndHorizontal();
            if (!warping)
                GUILayout.Label("<i>Warp → (Approve) to engage. Refused if a vessel isn't warp-stable.</i>");
        }

        // Live orbital readouts for the controlled vessel (NAV-8): Ap/Pe (altitude
        // above the parent surface), inclination, eccentricity, period — recovered
        // from the flown state, same orbit the map draws and marks AN/DN on.
        private void DrawOrbitInfo(VesselId id)
        {
            if (!Peer.World.Vessels.TryGetValue(id, out var hv)) return;
            var parent = hv.Orbit.ParentBody;
            if (!_seedBodies.TryGet(parent, out var body)) return;
            var orbit = LiveOrbit(id, parent) ?? hv.Orbit;
            double ap = orbit.SemiMajorAxis * (1.0 + orbit.Eccentricity) - body.Radius;
            double pe = orbit.SemiMajorAxis * (1.0 - orbit.Eccentricity) - body.Radius;

            GUILayout.Space(4);
            GUILayout.Label($"orbit: {parent}");
            GUILayout.Label($"Ap {FmtM(ap)}   Pe {FmtM(pe)}");
            GUILayout.Label($"incl {orbit.Inclination * Mathf.Rad2Deg:F1}°   e {orbit.Eccentricity:F3}   T {FmtDur(orbit.Period(body.GravParameterMu))}");
        }

        private static string FmtM(double m) =>
            System.Math.Abs(m) < 1000.0 ? $"{m:F0} m" : $"{m / 1000.0:F0} km";

        private static string FmtDur(double s)
        {
            if (double.IsNaN(s) || double.IsInfinity(s) || s <= 0) return "—";
            if (s < 3600) return $"{s / 60.0:F1} min";
            if (s < 86400) return $"{s / 3600.0:F1} h";
            return $"{s / 86400.0:F1} d";
        }

        // game-seconds → "Dd HH:MM:SS" mission clock.
        private static string FmtClock(double s)
        {
            if (double.IsNaN(s) || s < 0) s = 0;
            long total = (long)s;
            long days = total / 86400; total %= 86400;
            long h = total / 3600; total %= 3600;
            long m = total / 60; long sec = total % 60;
            return $"{days}d {h:00}:{m:00}:{sec:00}";
        }

        private void AxisRow(string label, System.Action<double> nudge)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(70));
            if (GUILayout.Button("-10")) nudge(-10);
            if (GUILayout.Button("-1")) nudge(-1);
            if (GUILayout.Button("+1")) nudge(1);
            if (GUILayout.Button("+10")) nudge(10);
            GUILayout.EndHorizontal();
        }

        private void LateUpdate()
        {
            if (MapOpen) return; // map camera owns the screen; skip the flight scene
            _renderer?.Render(Flight, _lastThrottle, _lastAttitude);
            _vabPreview?.Tick(Camera.main, Vab, VabOpen); // live 3D VAB preview + mouse placement
            // Skybox rides the same float-local frame as the renderer; the
            // controlled vessel anchors the camera, so bodies' world positions
            // resolve to local directions on the inverted-sphere shell.
            // The seed BodyRegistry is reconstructed client-side from
            // WorldSeed (deterministic — PERSIST-3); future custom-body systems
            // will need it serialised in the handshake.
            if (_skybox != null && Flight.ControlledVesselId is not null)
            {
                var cam = Camera.main;
                if (cam != null)
                {
                    var pos = Flight.ControlledState.Position;
                    var sunDir = _seedBodies.WorldPositionOf(_starBody, Flight.ServerGameTime)
                                 - pos;
                    _skybox.Render(_seedBodies, pos, Flight.ServerGameTime, sunDir);
                }
            }
        }

        private void OnDestroy()
        {
            _renderer?.Clear();
            _skybox?.Clear();
            _vabPreview?.Dispose();
            _transport?.Dispose();
        }
    }
}