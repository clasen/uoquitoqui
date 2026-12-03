using System;
using Unity.Collections;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Android capture through the voice communication source, which runs the device's echo
    /// canceller against what the phone is playing. Needs the audio mode set by
    /// <see cref="AudioRoute"/>. The system picks the microphone: built-in or headset.
    /// </summary>
    internal sealed class AndroidVoiceMicrophone : IMicrophoneSource
    {
        // android.media.MediaRecorder.AudioSource, AudioFormat and AudioRecord constants.
        private const int SourceVoiceCommunication = 7;
        private const int ChannelInMono = 16;
        private const int EncodingPcm16Bit = 2;
        private const int StateInitialized = 1;
        private const int ReadNonBlocking = 1;

        private const int BytesPerSample = sizeof(short);
        /// <summary>Audio the system keeps between two reads; a longer frame hitch drops the excess.</summary>
        private const float BufferSeconds = 0.5f;

        private readonly jvalue[] _readArguments = new jvalue[3];
        private AndroidJavaObject _record;
        private AndroidJavaObject _echoCanceler;
        private AndroidJavaObject _buffer;
        private IntPtr _readMethod;
        private NativeArray<short> _pcm;
        private float[] _samples = Array.Empty<float>();
        private bool _lost;

        public AndroidVoiceMicrophone(int sampleRate)
        {
            SampleRate = sampleRate;
        }

        public bool IsRecording => _record != null && !_lost;
        public int Channels => 1;
        public int SampleRate { get; }

        public void Open(string device)
        {
            int bufferBytes;
            using (var recordClass = new AndroidJavaClass("android.media.AudioRecord"))
            {
                var minimum = recordClass.CallStatic<int>("getMinBufferSize", SampleRate, ChannelInMono, EncodingPcm16Bit);
                if (minimum <= 0) throw new InvalidOperationException($"Microphone does not record at {SampleRate} Hz");
                var wanted = Mathf.CeilToInt(SampleRate * BufferSeconds) * BytesPerSample;
                bufferBytes = Mathf.Max(minimum, wanted);
                bufferBytes += bufferBytes % BytesPerSample;
            }

            try
            {
                _record = new AndroidJavaObject(
                    "android.media.AudioRecord", SourceVoiceCommunication, SampleRate, ChannelInMono, EncodingPcm16Bit, bufferBytes);
            }
            catch (AndroidJavaException error)
            {
                throw new InvalidOperationException("Could not open the microphone", error);
            }
            if (_record.Call<int>("getState") != StateInitialized)
            {
                Close();
                throw new InvalidOperationException("Could not open the microphone");
            }

            EnableEchoCanceler(_record.Call<int>("getAudioSessionId"));

            using (var byteBuffer = new AndroidJavaClass("java.nio.ByteBuffer"))
            {
                _buffer = byteBuffer.CallStatic<AndroidJavaObject>("allocateDirect", bufferBytes);
            }
            _pcm = AndroidJNI.GetDirectByteBuffer(_buffer.GetRawObject()).Reinterpret<short>(sizeof(byte));
            _samples = new float[_pcm.Length];
            _readMethod = AndroidJNI.GetMethodID(_record.GetRawClass(), "read", "(Ljava/nio/ByteBuffer;II)I");
            _readArguments[0].l = _buffer.GetRawObject();
            _readArguments[1].i = bufferBytes;
            _readArguments[2].i = ReadNonBlocking;

            _lost = false;
            _record.Call("startRecording");
        }

        public ReadOnlySpan<float> Read()
        {
            var bytes = AndroidJNI.CallIntMethod(_record.GetRawObject(), _readMethod, _readArguments);
            if (bytes < 0)
            {
                // The recorder died with its audio route: MicrophoneInput opens a new one.
                _lost = true;
                return default;
            }

            var count = bytes / BytesPerSample;
            for (var i = 0; i < count; i++) _samples[i] = _pcm[i] / 32768f;
            return new ReadOnlySpan<float>(_samples, 0, count);
        }

        public void Close()
        {
            if (_echoCanceler != null)
            {
                _echoCanceler.Call("release");
                _echoCanceler.Dispose();
                _echoCanceler = null;
            }
            if (_record != null)
            {
                _record.Call("release");
                _record.Dispose();
                _record = null;
            }
            _buffer?.Dispose();
            _buffer = null;
            _pcm = default;
        }

        private void EnableEchoCanceler(int audioSession)
        {
            using (var cancelerClass = new AndroidJavaClass("android.media.audiofx.AcousticEchoCanceler"))
            {
                if (cancelerClass.CallStatic<bool>("isAvailable"))
                {
                    _echoCanceler = cancelerClass.CallStatic<AndroidJavaObject>("create", audioSession);
                }
            }
            if (_echoCanceler == null)
            {
                Debug.LogWarning("This device has no echo canceller: voice on the loudspeaker will echo");
                return;
            }
            _echoCanceler.Call<int>("setEnabled", true);
        }
    }
}
