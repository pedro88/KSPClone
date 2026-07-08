#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>
    /// Decides whether a vessel can be commanded at all (M4-T05, COMMS-4): it is
    /// commandable iff it has onboard crew (a human occupying a station) OR a
    /// CommNet link. A vessel with neither is dead-stick — remote/ground commands
    /// and the automation fallback are both inert on it. This is the inverse
    /// corner of Constitution Art. 5: no local crew and no network ⇒ no authority.
    /// </summary>
    public sealed class CommandabilityGate
    {
        private readonly ControlRegistry _controls;
        private readonly LinkStatusService _links;

        public CommandabilityGate(ControlRegistry controls, LinkStatusService links)
        {
            _controls = controls;
            _links = links;
        }

        public bool IsCommandable(VesselId vesselId) =>
            _controls.IsOccupied(vesselId) || _links.IsLinked(vesselId);
    }
}
