#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// iOS capture through the system's voice processing unit, which cancels the echo of what
    /// the phone is playing. The system picks the microphone: built-in or headset.
    /// </summary>
    internal sealed class IosVoiceMicrophone : IMicrophoneSource
    {
        private readonly float[] _samples;
        private bool _recording;

        public IosVoiceMicrophone(int sampleRate)
        {
            SampleRate = sampleRate;
            _samples = new float[sampleRate];
        }

        public bool IsRecording => _recording;
        public int Channels => 1;
        public int SampleRate { get; }

        public void Open(string device)
        {
            if (!UoquitoquiVoiceCaptureStart(SampleRate)) throw new InvalidOperationException("Could not open the microphone");
            _recording = true;
        }

        public ReadOnlySpan<float> Read()
        {
            var frames = UoquitoquiVoiceCaptureRead(_samples, _samples.Length);
            return new ReadOnlySpan<float>(_samples, 0, frames);
        }

        public void Close()
        {
            if (!_recording) return;
            _recording = false;
            UoquitoquiVoiceCaptureStop();
        }

        [DllImport("__Internal")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool UoquitoquiVoiceCaptureStart(int sampleRate);

        [DllImport("__Internal")]
        private static extern int UoquitoquiVoiceCaptureRead([Out] float[] samples, int maxFrames);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceCaptureStop();
    }
}
#endif
