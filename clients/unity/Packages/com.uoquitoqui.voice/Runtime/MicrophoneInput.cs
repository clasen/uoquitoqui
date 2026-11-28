using System;
using Unity.WebRTC;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Feeds microphone samples into one WebRTC audio track. Switching device keeps the same
    /// track, so peer connections never need to renegotiate.
    /// </summary>
    internal sealed class MicrophoneInput : IDisposable
    {
        /// <summary>Unity's name for "whatever the system default is".</summary>
        public const string SystemDefault = null;

        private const int ClipSeconds = 1;

        public AudioStreamTrack Track { get; } = new AudioStreamTrack();
        public string Device { get; private set; }
        public float Level { get; private set; }

        private readonly int _sampleRate;
        private readonly float _stallTimeout;
        private double _windowStartedAt;
        private int _windowFrames;
        private AudioClip _clip;
        private float[] _samples = Array.Empty<float>();
        private int _readPosition;

        public MicrophoneInput(int sampleRate, float stallTimeout)
        {
            _sampleRate = sampleRate;
            _stallTimeout = stallTimeout;
        }

        public bool Muted
        {
            get => !Track.Enabled;
            set => Track.Enabled = !value;
        }

        public void Open(string device)
        {
            Close();
            var clip = Microphone.Start(device, true, ClipSeconds, _sampleRate);
            if (clip == null) throw new InvalidOperationException($"Could not open microphone '{device}'");
            Device = device;
            _clip = clip;
            _readPosition = 0;
            _windowStartedAt = Time.realtimeSinceStartupAsDouble;
            _windowFrames = 0;
            _samples = new float[clip.samples * clip.channels];
        }

        /// <summary>Call once per frame: forwards whatever the microphone captured since the last call.</summary>
        public void Pump()
        {
            if (_clip == null || !Microphone.IsRecording(Device))
            {
                // The device in use was unplugged: continue on the system default once one exists.
                Level = 0;
                if (Microphone.devices.Length == 0) return;
                Open(SystemDefault);
                return;
            }

            if (IsStarved())
            {
                Open(Device);
                return;
            }

            var position = Microphone.GetPosition(Device);
            var frames = position - _readPosition;
            if (frames < 0) frames += _clip.samples;
            if (frames == 0) return;

            var captured = new Span<float>(_samples, 0, frames * _clip.channels);
            _clip.GetData(captured, _readPosition);
            _readPosition = position;
            _windowFrames += frames;
            Track.SetData(captured, _clip.channels, _clip.frequency);

            var sum = 0f;
            foreach (var sample in captured) sum += sample * sample;
            Level = Muted ? 0 : Mathf.Sqrt(sum / captured.Length);
        }

        /// <summary>
        /// The system can stall a recording, or let it crawl, when the audio route or device
        /// changes (seen on Android). True once a full window delivered under a quarter of its
        /// samples; the margin absorbs the delay before a freshly opened device starts delivering.
        /// </summary>
        private bool IsStarved()
        {
            var elapsed = Time.realtimeSinceStartupAsDouble - _windowStartedAt;
            if (elapsed < _stallTimeout) return false;
            var starved = _windowFrames < elapsed * _clip.frequency / 4;
            _windowStartedAt = Time.realtimeSinceStartupAsDouble;
            _windowFrames = 0;
            return starved;
        }

        public void Dispose()
        {
            Close();
            Track.Dispose();
        }

        private void Close()
        {
            if (_clip == null) return;
            Microphone.End(Device);
            UnityEngine.Object.Destroy(_clip);
            _clip = null;
        }
    }
}
