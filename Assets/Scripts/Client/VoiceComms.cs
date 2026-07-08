#nullable enable annotations

using UnityEngine;
using KSPClone.SimCore;

namespace KSPClone.Client
{
    /// <summary>
    /// In-game voice (M4-T08, COMMS-2), push-to-talk on <b>T</b>. Captures the
    /// mic, ships 16-bit PCM frames to the server (which relays them over the
    /// CommNet only while the sender is linked), and plays received frames while
    /// the local vessel is linked — so voice is cut in blackout, out-of-band
    /// voice is untouched (ADR-0021).
    ///
    /// EXPERIMENTAL / in-editor bring-up required: raw PCM (no codec/jitter
    /// buffer), PlayOneShot playback. Bandwidth-heavy; fine for a 4-player LAN
    /// demo, not shippable audio. Everything is guarded so it can never throw
    /// into the frame loop. A real Opus-class pipeline is a later slice.
    /// </summary>
    [RequireComponent(typeof(ClientBootstrap))]
    public sealed class VoiceComms : MonoBehaviour
    {
        private const int SampleRate = 16000;
        private const float FrameSeconds = 0.1f; // ~100 ms frames
        private const KeyCode PushToTalk = KeyCode.T;

        private ClientBootstrap _c = null!;
        private AudioSource _playback = null!;
        private bool _subscribed;

        private string? _device;
        private AudioClip? _recording;
        private int _readPos;
        private long _seq;

        private void Awake()
        {
            _c = GetComponent<ClientBootstrap>();
            _playback = gameObject.AddComponent<AudioSource>();
            _playback.spatialBlend = 0f;
        }

        private void Update()
        {
            if (_c.Peer == null) return;
            if (!_subscribed) { _c.Peer.VoiceReceived += OnVoice; _subscribed = true; }

            if (_c.Flight.ControlledVesselId is not VesselId me) { StopMic(); return; }
            bool linked = _c.Peer.LinkOf(me).IsLinked;

            if (Input.GetKey(PushToTalk) && linked && Microphone.devices.Length > 0)
                PumpMic(me);
            else
                StopMic();
        }

        private void PumpMic(VesselId me)
        {
            if (_recording == null)
            {
                _device = Microphone.devices[0];
                _recording = Microphone.Start(_device, true, 1, SampleRate);
                _readPos = 0;
            }

            int micPos = Microphone.GetPosition(_device);
            if (micPos < 0 || _recording == null) return;

            int frame = Mathf.Max(1, (int)(SampleRate * FrameSeconds));
            int available = micPos - _readPos;
            if (available < 0) available += _recording.samples; // wrapped
            while (available >= frame)
            {
                var samples = new float[frame];
                _recording.GetData(samples, _readPos);       // reads circularly
                _readPos = (_readPos + frame) % _recording.samples;
                available -= frame;

                var pcm = new byte[frame * 2];
                for (int i = 0; i < frame; i++)
                {
                    short s = (short)Mathf.Clamp(samples[i] * 32767f, -32768f, 32767f);
                    pcm[i * 2] = (byte)(s & 0xFF);
                    pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
                }
                _c.Peer.SendVoice(new VoiceMessage(me, _seq++, pcm));
            }
        }

        private void StopMic()
        {
            if (_recording == null) return;
            if (_device != null && Microphone.IsRecording(_device)) Microphone.End(_device);
            _recording = null;
        }

        private void OnVoice(VoiceMessage msg)
        {
            // Recipient-side gate (first cut): only play while our vessel is linked.
            if (_c.Flight.ControlledVesselId is not VesselId me || !_c.Peer.LinkOf(me).IsLinked) return;
            if (msg.Payload.Length < 2) return;

            int n = msg.Payload.Length / 2;
            var samples = new float[n];
            for (int i = 0; i < n; i++)
            {
                short s = (short)(msg.Payload[i * 2] | (msg.Payload[i * 2 + 1] << 8));
                samples[i] = s / 32768f;
            }
            var clip = AudioClip.Create("voice", n, 1, SampleRate, false);
            clip.SetData(samples, 0);
            _playback.PlayOneShot(clip);
        }

        private void OnDestroy()
        {
            if (_subscribed && _c != null && _c.Peer != null) _c.Peer.VoiceReceived -= OnVoice;
            StopMic();
        }
    }
}
