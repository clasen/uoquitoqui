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

        public AudioStreamTrack Track { get; } = new AudioStreamTrack();
        public string Device { get; private set; }
        public float Level { get; private set; }

        private readonly IMicrophoneSource _source;
        private readonly VoiceSettings _settings;
        private double _windowStartedAt;
        private int _windowFrames;
        private double _retryAt;
        private EchoCanceller _echoCanceller;
        private AudioListener _listener;
        private EchoReferenceTap _tap;

        public MicrophoneInput(VoiceSettings settings)
        {
            _settings = settings;
            _source = CreateSource(settings.microphoneSampleRate);
        }

        /// <summary>
        /// Phones capture through the system's voice path and then through <see cref="EchoCanceller"/>,
        /// since many phones cancel too little on their own. There the system chooses the
        /// microphone, so no device is selectable.
        /// </summary>
        private static bool UsesSystemVoiceCapture =>
            Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer;

        public static string[] Devices => UsesSystemVoiceCapture ? Array.Empty<string>() : Microphone.devices;
        public static bool Available => UsesSystemVoiceCapture || Microphone.devices.Length > 0;

        public bool Muted
        {
            get => !Track.Enabled;
            set => Track.Enabled = !value;
        }

        public void Open(string device)
        {
            _source.Close();
            _source.Open(device);
            Device = device;
            _windowStartedAt = Time.realtimeSinceStartupAsDouble;
            _windowFrames = 0;
            _echoCanceller?.Reset();
        }

        /// <summary>Call once per frame: forwards whatever the microphone captured since the last call.</summary>
        public void Pump()
        {
            if (!_source.IsRecording)
            {
                // The device in use was unplugged: continue on the system default once one exists.
                Level = 0;
                if (Available && Time.realtimeSinceStartupAsDouble >= _retryAt) Reopen(SystemDefault);
                return;
            }

            if (IsStarved())
            {
                Reopen(Device);
                return;
            }

            var captured = _source.Read();
            _windowFrames += captured.Length / _source.Channels;
            if (UsesSystemVoiceCapture)
            {
                FollowAudioOutput();
                captured = _echoCanceller.Process(captured);
            }
            if (captured.IsEmpty) return;
            Track.SetData(captured, _source.Channels, _source.SampleRate);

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
            if (elapsed < _settings.microphoneStallTimeout) return false;
            var starved = _windowFrames < elapsed * _source.SampleRate / 4;
            _windowStartedAt = Time.realtimeSinceStartupAsDouble;
            _windowFrames = 0;
            return starved;
        }

        /// <summary>
        /// The microphone can be unavailable for a while, for example during a phone call:
        /// keep the room running and try again after another stall window.
        /// </summary>
        private void Reopen(string device)
        {
            try
            {
                Open(device);
            }
            catch (InvalidOperationException error)
            {
                Debug.LogWarning($"Microphone is unavailable, retrying: {error.Message}");
                _retryAt = Time.realtimeSinceStartupAsDouble + _settings.microphoneStallTimeout;
            }
        }

        public void Dispose()
        {
            _source.Close();
            Track.Dispose();
            if (_tap != null) UnityEngine.Object.Destroy(_tap);
            _echoCanceller?.Dispose();
        }

        /// <summary>
        /// Keeps the echo canceller listening to what Unity plays: the output sample rate changes
        /// with the audio device, and the AudioListener changes with the scene.
        /// </summary>
        private void FollowAudioOutput()
        {
            var outputSampleRate = AudioSettings.outputSampleRate;
            if (_echoCanceller == null || _echoCanceller.RenderSampleRate != outputSampleRate)
            {
                var replaced = _echoCanceller;
                _echoCanceller = new EchoCanceller(
                    _source.SampleRate, outputSampleRate,
                    _settings.microphoneAutomaticGain, _settings.microphoneMinGain, _settings.microphoneMaxGain);
                if (_tap != null) _tap.Target = _echoCanceller;
                replaced?.Dispose();
            }

            if (_listener != null && _listener.isActiveAndEnabled) return;
            if (_tap != null) UnityEngine.Object.Destroy(_tap);
            _listener = UnityEngine.Object.FindAnyObjectByType<AudioListener>();
            if (_listener == null) return;
            _tap = _listener.gameObject.AddComponent<EchoReferenceTap>();
            _tap.Target = _echoCanceller;
        }

        private static IMicrophoneSource CreateSource(int sampleRate)
        {
#if UNITY_IOS && !UNITY_EDITOR
            return new IosVoiceMicrophone(sampleRate);
#else
            if (Application.platform == RuntimePlatform.Android) return new AndroidVoiceMicrophone(sampleRate);
            return new UnityMicrophone(sampleRate);
#endif
        }
    }
}
