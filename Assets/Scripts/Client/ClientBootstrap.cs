using UnityEngine;
using KSPClone.Net;
using KSPClone.SimCore;
using KSPClone.Construction;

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
        // Deterministic seed hierarchy, reconstructed once client-side
        // (PERSIST-3). Bodies never change during a session, so we don't
        // rebuild the registry every frame.
        private BodyRegistry _seedBodies;
        public BodyRegistry SeedBodies => _seedBodies; // read-only, for the nav HUD
        private float _lastThrottle;
        private Vector3 _lastAttitude;

        // Start (not Awake): if the server lives in the same scene, its Awake
        // has already started the listener by the time we connect here.
        private void Start()
        {
            _transport = new LiteNetLibClientTransport();
            Peer = new ClientNetPeer(_transport);
            Peer.HandshakeReceived += OnHandshake;
            Peer.SnapshotReceived += Flight.OnSnapshotBundle;
            _renderer = new ClientWorldRenderer(Camera.main != null ? Camera.main.transform : null);
            _skybox = new CelestialSkyboxRenderer(Camera.main != null ? Camera.main.transform : null);
            _seedBodies = WorldSeed.CreateBodies();
            Vab = new ClientVabModel(Peer);
            _vabPreview = new VabPreview();
            Peer.DesignLaunchedReceived += OnDesignLaunched;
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
            if (Input.GetKeyDown(KeyCode.B)) VabOpen = !VabOpen;
            // Design-time and flight-time are separate (Constitution Art. 7):
            // while the VAB screen is up, swallow pilot input so build keys
            // (WASD/Q/E/throttle) don't fly the vessel behind the editor.
            if (VabOpen) return;
            if (Flight.ControlledVesselId is null) return;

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

        private void LateUpdate()
        {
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
                    var sunDir = _seedBodies.WorldPositionOf(CelestialBodyId.Sun, Flight.ServerGameTime)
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