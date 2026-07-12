#nullable enable annotations

using System;
using KSPClone.Terrain;

namespace KSPClone.Eva
{
    /// <summary>
    /// SPEC-COOP-05 — the welding gesture (kit_etancheite), engine-free core.
    /// The client renders and feeds thrust input; this state machine owns the
    /// physics and the quality. Deterministic (REQ-05-006): drift and jet come
    /// from the integer-hash noise seeded per repair, so the same inputs
    /// replay to the same outcome on any machine.
    ///
    /// All feel constants live in <see cref="WeldingTuning"/> with defaults
    /// equal to the validated HTML prototype — playtest retouches are data
    /// changes, not code changes.
    /// </summary>
    public readonly struct WeldingTuning
    {
        public readonly double ToleranceM;      // reticle-to-crack distance that welds
        public readonly double ThrustAccel;     // reticle thrust at full input
        public readonly double DriftAccel;      // drift force amplitude at condition 5
        public readonly double JetForce;        // leak jet push while not isolated
        public readonly double WeldRate;        // crack fraction per second on target
        public readonly double Damping;         // velocity damping per second
        public readonly double TrembleAccel;    // stress > 0.8 input noise amplitude

        public WeldingTuning(double tol, double thrust, double drift, double jet,
                             double weldRate, double damping, double tremble)
        { ToleranceM = tol; ThrustAccel = thrust; DriftAccel = drift; JetForce = jet;
          WeldRate = weldRate; Damping = damping; TrembleAccel = tremble; }

        /// <summary>Prototype values (proto_soudure_eva.html).</summary>
        public static WeldingTuning Default => new(
            tol: 16, thrust: 340, drift: 42, jet: 150,
            weldRate: 0.16, damping: 1.8, tremble: 90);
    }

    public enum RepairQuality : byte { Bacle, Correct, Parfait }

    public sealed class WeldingGesture
    {
        // REQ-05-003 thresholds (data-driven later via repair_minigames.json).
        public const double ParfaitThreshold = 0.80;
        public const double CorrectThreshold = 0.55;
        public const double ParfaitDurabilityRefund = 0.03;
        public const double BacleWearPenalty = 0.05;

        private readonly WeldingTuning _t;
        private readonly KerbonautStats _stats;
        private readonly long _seed;
        private readonly double _idealTimeS;

        // Reticle state (2D gesture plane, metres are canvas-arbitrary units).
        private double _px, _py, _vx, _vy;
        private double _time;

        public double CrackFront01 { get; private set; }   // weld progress along the crack
        public bool SectionIsolated { get; set; }          // coop hook: kills the jet (REQ-05-005)
        public bool Done => CrackFront01 >= 1.0;
        public double ElapsedS => _time;
        private double? _weldStart;   // first crack contact — approach time is
                                      // not welding (the RepairJob clock already
                                      // charges for it), quality starts here.

        /// <summary>Weld efficiency: ideal weld time / time since first contact, in (0,1].</summary>
        public double Quality01 => Done && _weldStart is double t0
            ? Math.Min(1.0, _idealTimeS / Math.Max(_time - t0, _idealTimeS)) : 0.0;

        public WeldingGesture(in KerbonautStats stats, long seed, WeldingTuning? tuning = null)
        {
            _t = tuning ?? WeldingTuning.Default;
            _stats = stats;
            _seed = seed;
            _idealTimeS = 1.0 / _t.WeldRate;
            // start the reticle off the crack origin
            _px = 40; _py = -30;
        }

        /// <summary>Crack path: a noisy horizontal polyline, param s in [0,1].</summary>
        public (double x, double y) CrackPoint(double s)
        {
            double x = -120 + 240 * s;
            double y = (Noise3D.Fbm(s * 2.0, 0.7, 0.3, _seed, 3) - 0.5) * 120;
            return (x, y);
        }

        /// <summary>
        /// One deterministic step. inputX/Y in [-1,1] — the player pushes the
        /// reticle (REQ-05-001), never places it. Returns monoprop used.
        /// </summary>
        public double Step(double inputX, double inputY, double dt)
        {
            if (Done || dt <= 0) return 0;
            _time += dt;

            // stress > 0.8: the hands tremble — noise on the INPUT, as specced.
            if (_stats.Stress > 0.8)
            {
                inputX += (Noise3D.Value(_time * 6.0, 1.1, 0, _seed + 7) - 0.5) * 2.0 * _t.TrembleAccel / _t.ThrustAccel;
                inputY += (Noise3D.Value(_time * 6.0, 2.3, 0, _seed + 7) - 0.5) * 2.0 * _t.TrembleAccel / _t.ThrustAccel;
            }
            double mag = Math.Sqrt(inputX * inputX + inputY * inputY);
            if (mag > 1) { inputX /= mag; inputY /= mag; mag = 1; }

            // EVA drift (condition physique scales it: less fit, more drift).
            double driftScale = 1.5 - 0.1 * _stats.ConditionPhysique;
            double ax = _t.ThrustAccel * inputX
                      + (Noise3D.Fbm(_time * 0.35, 0.0, 0.5, _seed + 1, 3) - 0.5) * 2 * _t.DriftAccel * driftScale;
            double ay = _t.ThrustAccel * inputY
                      + (Noise3D.Fbm(0.0, _time * 0.35, 0.5, _seed + 2, 3) - 0.5) * 2 * _t.DriftAccel * driftScale;

            // Leak jet: pushes away from the crack front while the section is live.
            if (!SectionIsolated)
            {
                var (cx, cy) = CrackPoint(CrackFront01);
                double dx = _px - cx, dy = _py - cy;
                double d = Math.Max(Math.Sqrt(dx * dx + dy * dy), 4.0);
                ax += dx / d * _t.JetForce;
                ay += dy / d * _t.JetForce;
            }

            _vx += ax * dt; _vy += ay * dt;
            double damp = Math.Max(0, 1.0 - _t.Damping * dt);
            _vx *= damp; _vy *= damp;
            _px += _vx * dt; _py += _vy * dt;

            // Weld while the reticle holds the crack front (REQ-05-002: the
            // front never regresses — poor play only costs time).
            var (fx, fy) = CrackPoint(CrackFront01);
            double ex = _px - fx, ey = _py - fy;
            if (ex * ex + ey * ey <= _t.ToleranceM * _t.ToleranceM)
            {
                _weldStart ??= _time;
                CrackFront01 = Math.Min(1.0, CrackFront01 + _t.WeldRate * dt);
            }

            // Monoprop: same rule as the jetpack, scaled to gesture nudges.
            return Jetpack.BaseConsumption * 0.5 * mag * _stats.MonopropMultiplier * dt;
        }

        public (double x, double y) ReticlePosition => (_px, _py);

        public static RepairQuality Tier(double quality01) =>
            quality01 > ParfaitThreshold ? RepairQuality.Parfait
            : quality01 >= CorrectThreshold ? RepairQuality.Correct
            : RepairQuality.Bacle;
    }

    /// <summary>
    /// Binds a gesture to its RepairJob (REQ-05-002): the job's stat-modified
    /// timer remains the 2x upper bound; gesture completion finishes the job
    /// early. Quality maps to the REQ-05-003 tier effects.
    /// </summary>
    public sealed class WeldingRepairSession
    {
        public readonly RepairJob Job;
        public readonly WeldingGesture Gesture;

        public WeldingRepairSession(RepairJob job, WeldingGesture gesture)
        { Job = job; Gesture = gesture; }

        /// <summary>Server tick. Returns true while running.</summary>
        public bool Tick(double inputX, double inputY, double dt, EvaSuit suit)
        {
            double used = Gesture.Step(inputX, inputY, dt);
            suit.Monoprop = Math.Max(0, suit.Monoprop - used);

            // The job clock runs at half speed while the gesture is unfinished
            // (worst case = 2x base, REQ-05-002) and jumps to done when the
            // weld closes.
            if (Gesture.Done)
            {
                while (Job.Tick(dt * 1e6)) { } // fast-forward to completion
                return false;
            }
            Job.Tick(dt * 0.5);
            return Job.Progress01 < 1.0; // 2x bound reached: repair completes anyway
        }

        public RepairQuality FinalTier =>
            Gesture.Done ? WeldingGesture.Tier(Gesture.Quality01) : RepairQuality.Bacle;

        public double DurabilityRefund =>
            FinalTier == RepairQuality.Parfait ? WeldingGesture.ParfaitDurabilityRefund : 0.0;

        public double WearPenalty =>
            FinalTier == RepairQuality.Bacle ? WeldingGesture.BacleWearPenalty : 0.0;
    }
}
