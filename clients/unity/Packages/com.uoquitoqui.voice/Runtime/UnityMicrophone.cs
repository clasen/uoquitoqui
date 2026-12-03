using System;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>Unity's own microphone capture. It has no echo cancellation: used off phones.</summary>
    internal sealed class UnityMicrophone : IMicrophoneSource
    {
        private const int ClipSeconds = 1;

        private readonly int _sampleRate;
        private string _device;
        private AudioClip _clip;
        private float[] _samples = Array.Empty<float>();
        private int _readPosition;

        public UnityMicrophone(int sampleRate)
        {
            _sampleRate = sampleRate;
        }

        public bool IsRecording => _clip != null && Microphone.IsRecording(_device);
        public int Channels => _clip.channels;
        public int SampleRate => _clip.frequency;

        public void Open(string device)
        {
            var clip = Microphone.Start(device, true, ClipSeconds, _sampleRate);
            if (clip == null) throw new InvalidOperationException($"Could not open microphone '{device}'");
            _device = device;
            _clip = clip;
            _readPosition = 0;
            _samples = new float[clip.samples * clip.channels];
        }

        public ReadOnlySpan<float> Read()
        {
            var position = Microphone.GetPosition(_device);
            var frames = position - _readPosition;
            if (frames < 0) frames += _clip.samples;
            if (frames == 0) return default;

            var captured = new Span<float>(_samples, 0, frames * _clip.channels);
            _clip.GetData(captured, _readPosition);
            _readPosition = position;
            return captured;
        }

        public void Close()
        {
            if (_clip == null) return;
            Microphone.End(_device);
            UnityEngine.Object.Destroy(_clip);
            _clip = null;
        }
    }
}
