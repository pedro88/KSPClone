#nullable enable annotations

namespace KSPClone.SimCore.Comms
{
    /// <summary>A vessel's authoritative CommNet link state (M4-T03, COMMS-1/2).</summary>
    public enum LinkStatus : byte
    {
        Blackout = 0,
        Linked = 1,
    }

    /// <summary>The committed link status plus the game-time it was entered.</summary>
    public readonly struct LinkState
    {
        public LinkStatus Status { get; }
        public double SinceGameTime { get; }

        public LinkState(LinkStatus status, double sinceGameTime)
        {
            Status = status; SinceGameTime = sinceGameTime;
        }

        public bool IsLinked => Status == LinkStatus.Linked;
    }
}
