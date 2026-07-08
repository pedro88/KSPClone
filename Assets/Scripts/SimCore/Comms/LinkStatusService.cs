#nullable enable annotations

using System.Collections.Generic;

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// Turns raw per-tick link evaluations into a stable, server-authoritative
    /// per-vessel <see cref="LinkState"/> with hysteresis (M4-T03, COMMS-1):
    /// a flip only commits after the new status has persisted for
    /// <see cref="DwellSeconds"/>, so a vessel skimming an occlusion edge does
    /// not chatter linked/blackout every tick. The first observation seeds the
    /// committed state immediately (no spurious initial blackout).
    ///
    /// Link is a pure function of geometry, so it is re-derived from scratch on
    /// restart — no stale row to persist (PERSIST-2 intent satisfied by
    /// re-derivation).
    /// </summary>
    public sealed class LinkStatusService
    {
        public double DwellSeconds { get; }

        private readonly Dictionary<VesselId, LinkState> _committed = new();
        private readonly Dictionary<VesselId, (LinkStatus status, double since)> _pending = new();

        public LinkStatusService(double dwellSeconds = 2.0) => DwellSeconds = dwellSeconds;

        /// <summary>
        /// Feed one raw evaluation for a vessel at <paramref name="nowGameTime"/>.
        /// Commits a flip only after the opposite status holds for the dwell.
        /// </summary>
        public void Observe(VesselId id, bool rawLinked, double nowGameTime)
        {
            var raw = rawLinked ? LinkStatus.Linked : LinkStatus.Blackout;

            if (!_committed.TryGetValue(id, out var current))
            {
                _committed[id] = new LinkState(raw, nowGameTime); // seed immediately
                _pending.Remove(id);
                return;
            }

            if (raw == current.Status) { _pending.Remove(id); return; }

            if (_pending.TryGetValue(id, out var p) && p.status == raw)
            {
                if (nowGameTime - p.since >= DwellSeconds)
                {
                    _committed[id] = new LinkState(raw, nowGameTime);
                    _pending.Remove(id);
                }
            }
            else
            {
                _pending[id] = (raw, nowGameTime);
            }
        }

        public LinkState StateOf(VesselId id) =>
            _committed.TryGetValue(id, out var s) ? s : new LinkState(LinkStatus.Blackout, 0.0);

        public bool IsLinked(VesselId id) =>
            _committed.TryGetValue(id, out var s) && s.Status == LinkStatus.Linked;

        public void Forget(VesselId id) { _committed.Remove(id); _pending.Remove(id); }
    }
}
