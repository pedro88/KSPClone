#nullable enable annotations

using System;
using System.Collections.Generic;

namespace KSPClone.SimCore
{
    /// <summary>
    /// Warp-hold (TIME-8, ADR-0023): lets a crew warp while flying. On an
    /// on-rails warp the gate has already verified every active-physics vessel
    /// is <see cref="WarpStability.Stable"/>, so this controller demotes them all
    /// to on-rails for the warp's duration (even occupied ones — unlike the
    /// unattended PHYS-3 path) and restores the occupied ones to active-physics
    /// when the warp ends. Unattended held vessels stay on-rails (their correct
    /// resting state), avoiding a promote/demote churn.
    ///
    /// Reuses the existing transition machinery: <see cref="DemotionController.ForceDemote"/>
    /// fires <c>VesselDemoted</c> (host tears down the rigid body); a queued
    /// <see cref="PromotionController.RequestPlayerLoad"/> re-spawns it at the
    /// warp-endpoint on-rails state. Physics warp (≤4×) is left alone — it keeps
    /// stepping physics, so nothing is held.
    /// </summary>
    public sealed class WarpHoldController
    {
        private readonly SimWorld _world;
        private readonly DemotionController _demotion;
        private readonly PromotionController _promotion;
        private readonly Func<VesselId, bool>? _isOccupied;
        private readonly WarpStabilityClassifier _stability = new();
        private readonly HashSet<VesselId> _held = new();

        public WarpHoldController(
            SimWorld world,
            DemotionController demotion,
            PromotionController promotion,
            WarpStateMachine warp,
            Func<VesselId, bool>? isOccupied = null)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _demotion = demotion ?? throw new ArgumentNullException(nameof(demotion));
            _promotion = promotion ?? throw new ArgumentNullException(nameof(promotion));
            _isOccupied = isOccupied;
            if (warp is null) throw new ArgumentNullException(nameof(warp));
            warp.WarpStarted += OnWarpStarted;
            warp.WarpEnded += OnWarpEnded;
        }

        /// <summary>Vessels currently held on-rails for the active warp.</summary>
        public IReadOnlyCollection<VesselId> Held => _held;

        private void OnWarpStarted(WarpRequest request)
        {
            if (request.Kind != WarpKind.OnRails) return; // physics warp keeps physics
            _held.Clear();
            if (_world.Bodies is not { } bodies) return;
            double t = _world.Clock.GameTimeSeconds;
            // Snapshot ids first — demotion mutates the vessel collection's state.
            var toHold = new List<VesselId>();
            foreach (var v in _world.Vessels.Values)
                if (v.State == VesselState.ActivePhysics) toHold.Add(v.Id);
            foreach (var id in toHold)
            {
                if (!_world.Vessels.TryGetValue(id, out var v)) continue;
                _stability.Classify(v, bodies, t, underAtmosphere: false, out bool landed);
                // Landed vessels hold at a fixed offset (a Kepler fit would sink
                // them); orbiting vessels rail on their fitted conic.
                bool held = landed ? _demotion.ForceHoldLanded(id) : _demotion.ForceDemote(id);
                if (held) _held.Add(id);
            }
        }

        private void OnWarpEnded(WarpRequest request, WarpStateMachine.WarpEndReason reason)
        {
            foreach (var id in _held)
            {
                // Restore only occupied vessels; unattended ones belong on-rails.
                if (_isOccupied is null || _isOccupied(id))
                    _promotion.RequestPlayerLoad(id);
            }
            _held.Clear();
        }
    }
}
