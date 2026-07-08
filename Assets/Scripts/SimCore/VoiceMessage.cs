#nullable enable annotations

namespace KSPClone.SimCore
{
    /// <summary>
    /// One in-game voice frame on the wire (M4-T08, COMMS-2): the sender's
    /// vessel, a sequence number (for the client jitter/ordering), and an opaque
    /// PCM/codec payload. The server routes it over the CommNet via
    /// <see cref="Comms.CommsRouter"/> and never inspects the payload.
    /// </summary>
    public readonly struct VoiceMessage
    {
        public VesselId SenderVesselId { get; }
        public long Seq { get; }
        public byte[] Payload { get; }

        public VoiceMessage(VesselId senderVesselId, long seq, byte[] payload)
        {
            SenderVesselId = senderVesselId;
            Seq = seq;
            Payload = payload;
        }
    }
}
