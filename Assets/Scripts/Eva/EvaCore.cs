#nullable enable annotations

using System;
using KSPClone.SimCore;
using KSPClone.Terrain;

namespace KSPClone.Eva
{
    /// <summary>
    /// Engine-free EVA core. Server-simulated, deterministic, unit-tested:
    /// the Unity layer only feeds inputs and renders. Formulas come from the
    /// crew system content (crew_system.json) and the spares spec
    /// (SPEC-COOP-03) — every constant here is quoted from one of the two.
    /// </summary>
    public enum EvaState : byte
    {
        InVessel, Jetpack, Walking, Repairing, Transferring, Incapacitated,
    }

    /// <summary>The crew attributes EVA cares about (1..10, 5 = average).</summary>
    public readonly struct KerbonautStats
    {
        public readonly int Ingenierie;
        public readonly int ConditionPhysique;
        public readonly int Science;
        public readonly bool IsEngineerSpec;   // spécialisation ingénieur
        public readonly bool HasBricoleur;     // trait
        /// <summary>0..1 — above 0.8 repairs slow down by 50% (crew system).</summary>
        public readonly double Stress;

        public KerbonautStats(int ingenierie, int conditionPhysique, int science,
                              bool isEngineerSpec = false, bool hasBricoleur = false, double stress = 0.0)
        {
            Ingenierie = ingenierie; ConditionPhysique = conditionPhysique; Science = science;
            IsEngineerSpec = isEngineerSpec; HasBricoleur = hasBricoleur; Stress = stress;
        }

        /// <summary>crew_system: repair_time * (1.6 - 0.11 * ingénierie) * (stress > 0.8 ? 1.5 : 1).</summary>
        public double RepairTimeMultiplier =>
            (1.6 - 0.11 * Ingenierie) * (Stress > 0.8 ? 1.5 : 1.0);

        /// <summary>crew_system: monoprop consumed * (1.4 - 0.08 * condition physique).</summary>
        public double MonopropMultiplier => 1.4 - 0.08 * ConditionPhysique;

        /// <summary>crew_system: EVA move speed * (0.8 + 0.04 * condition physique).</summary>
        public double MoveSpeedMultiplier => 0.8 + 0.04 * ConditionPhysique;
    }

    /// <summary>EVA suit resources and cargo (REQ-03-021: two spare slots).</summary>
    public sealed class EvaSuit
    {
        public const double MonopropCapacity = 5.0;   // units
        public const int SpareSlots = 2;

        public double Monoprop = MonopropCapacity;
        public readonly string?[] Spares = new string?[SpareSlots]; // spare type ids, null = empty

        public int CarriedSpares { get { int n = 0; foreach (var s in Spares) if (s != null) n++; return n; } }

        public bool Carry(string spareType)
        {
            for (int i = 0; i < SpareSlots; i++)
                if (Spares[i] is null) { Spares[i] = spareType; return true; }
            return false;
        }

        public bool Drop(string spareType)
        {
            for (int i = 0; i < SpareSlots; i++)
                if (Spares[i] == spareType) { Spares[i] = null; return true; }
            return false;
        }

        public bool Has(string spareType)
        {
            foreach (var s in Spares) if (s == spareType) return true;
            return false;
        }
    }

    /// <summary>
    /// Jetpack translation, impulse-integrated by the server tick. Budget is
    /// explicit: at full throttle the suit spends BaseConsumption u/s for
    /// ThrustAccel m/s² — a nominal Δv of ThrustAccel · Capacity/BaseConsumption
    /// = 500 m/s at stats 5, scaled by the crew multiplier and the +15% per
    /// carried spare rule (REQ-03-021).
    /// </summary>
    public static class Jetpack
    {
        public const double ThrustAccel = 2.0;        // m/s² at full input
        public const double BaseConsumption = 0.02;   // u/s at full input, stats 5

        /// <summary>One server step. Input axes in [-1,1]^3, body-local frame.</summary>
        public static (Vector3d newVel, double monopropUsed) Step(
            Vector3d vel, Vector3d input, in KerbonautStats stats, int carriedSpares, double dt)
        {
            double mag = Math.Min(1.0, input.Length);
            if (mag <= 0) return (vel, 0);
            var dir = input * (1.0 / input.Length);

            double consumption = BaseConsumption * mag * stats.MonopropMultiplier
                                 * (1.0 + 0.15 * carriedSpares) * dt; // REQ-03-021
            return (vel + dir * (ThrustAccel * mag * dt), consumption);
        }

        /// <summary>Nominal Δv budget for a full tank at these stats/cargo.</summary>
        public static double DvBudget(in KerbonautStats stats, int carriedSpares) =>
            ThrustAccel * EvaSuit.MonopropCapacity
            / (BaseConsumption * stats.MonopropMultiplier * (1.0 + 0.15 * carriedSpares));
    }

    /// <summary>
    /// Surface locomotion on the cubesphere terrain: walk glued to the
    /// analytic height field, jump ballistically under the body's real
    /// gravity, fall back to ground contact. Positions are body-local doubles.
    /// </summary>
    public static class SurfaceLocomotion
    {
        public const double BaseWalkSpeed = 2.0;       // m/s at stats 5 (×MoveSpeedMultiplier)
        public const double BaseJumpSpeed = 3.0;       // m/s vertical at stats 5
        public const double GroundSnap = 0.05;         // m — glued when within this
        public const double MaxSlopeDegrees = 55.0;

        public readonly struct State
        {
            public readonly Vector3d Position;   // body-local
            public readonly Vector3d Velocity;   // used while airborne
            public readonly bool Grounded;
            public State(Vector3d p, Vector3d v, bool grounded) { Position = p; Velocity = v; Grounded = grounded; }
        }

        public static double SurfaceGravity(double bodyMu, Vector3d bodyLocalPos)
        {
            double r = bodyLocalPos.Length;
            return bodyMu / (r * r);
        }

        /// <summary>Walk step: move along the tangent plane, re-glue to terrain, refuse steep slopes.</summary>
        public static State Walk(in TerrainParams terrain, in State s, Vector3d inputTangent,
                                 in KerbonautStats stats, double dt)
        {
            if (!s.Grounded) return s;
            double speed = BaseWalkSpeed * stats.MoveSpeedMultiplier;
            var up = s.Position.Normalized();
            // project the input on the local tangent plane
            var tangent = inputTangent - up * Vector3d.Dot(inputTangent, up);
            if (tangent.Length < 1e-9) return s;
            tangent = tangent.Normalized();

            var candidate = s.Position + tangent * (speed * dt);
            double slope = SlopeDegrees(terrain, s.Position, candidate);
            if (slope > MaxSlopeDegrees) return s; // wall: no move

            return new State(Glue(terrain, candidate), Vector3d.Zero, grounded: true);
        }

        /// <summary>Jump: leave the ground with body-relative vertical speed (crew-scaled).</summary>
        public static State Jump(in State s, in KerbonautStats stats)
        {
            if (!s.Grounded) return s;
            var up = s.Position.Normalized();
            double v = BaseJumpSpeed * stats.MoveSpeedMultiplier;
            return new State(s.Position + up * 0.02, up * v, grounded: false);
        }

        /// <summary>Airborne ballistic step under body gravity; lands on terrain contact.</summary>
        public static State Ballistic(in TerrainParams terrain, in State s, double bodyMu, double dt)
        {
            if (s.Grounded) return s;
            var r = s.Position.Length;
            var g = s.Position * (-bodyMu / (r * r * r)); // -mu/r² along -r̂
            var vel = s.Velocity + g * dt;
            var pos = s.Position + vel * dt;

            if (TerrainCollision.AltitudeAboveGround(terrain, pos) <= 0)
                return new State(Glue(terrain, pos), Vector3d.Zero, grounded: true);
            return new State(pos, vel, grounded: false);
        }

        private static Vector3d Glue(in TerrainParams terrain, Vector3d pos)
        {
            var dir = pos.Normalized();
            double ground = terrain.RadiusM + TerrainCollision.QueryAltitude(terrain, dir);
            return dir * (ground + GroundSnap * 0.5);
        }

        private static double SlopeDegrees(in TerrainParams terrain, Vector3d from, Vector3d to)
        {
            double h0 = TerrainCollision.QueryAltitude(terrain, from.Normalized());
            double h1 = TerrainCollision.QueryAltitude(terrain, to.Normalized());
            double run = (to - from).Length;
            if (run < 1e-9) return 0;
            return Math.Atan2(Math.Abs(h1 - h0), run) * 180.0 / Math.PI;
        }
    }

    /// <summary>Proximity rules for spare hand-offs (SPEC-COOP-03 REQ-03-022).</summary>
    public static class TransferRules
    {
        public const double ContainerRangeM = 3.0;
        public const double KerbonautRangeM = 2.0;
        public const double DurationS = 3.0;

        public static bool CanReachContainer(Vector3d kerbonaut, Vector3d container) =>
            (kerbonaut - container).Length <= ContainerRangeM;

        public static bool CanReachKerbonaut(Vector3d a, Vector3d b) =>
            (a - b).Length <= KerbonautRangeM;
    }
}
