using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Removes from the microphone the echo of what the device plays, with the software echo
    /// canceller of WebRTC (the one browsers use), and optionally evens out the voice level
    /// with its automatic gain. It needs the played audio as reference:
    /// <see cref="WriteRender"/> receives it on the audio thread, <see cref="Process"/> cleans
    /// the microphone on the main thread.
    ///
    /// Both streams are consumed at the same pace, sample for sample, so the delay between a
    /// sound in the reference and its echo in the microphone stays constant. The canceller
    /// measures that delay by itself but cannot follow one that keeps moving.
    /// </summary>
    internal sealed class EchoCanceller : IDisposable
    {
#if UNITY_IOS && !UNITY_EDITOR
        private const string Library = "__Internal";
#else
        private const string Library = "uoquitoqui_aec";
#endif

        /// <summary>The canceller works on frames of 10 ms.</summary>
        private const int FramesPerSecond = 100;
        private const int RingSeconds = 1;
        /// <summary>
        /// Reference kept waiting for the microphone. It only grows past its usual level when the
        /// microphone lost samples; the excess is dropped so the echo delay stays in range.
        /// </summary>
        private const float MaxRenderBacklogSeconds = 0.4f;
        /// <summary>
        /// How long the microphone waits for its reference before going on against silence,
        /// which happens when Unity's audio output is not running.
        /// </summary>
        private const float MaxCaptureWaitSeconds = 0.1f;

        public int RenderSampleRate { get; }

        private readonly IntPtr _handle;
        private readonly int _captureFrame;
        private readonly int _renderFrame;
        private readonly int _maxRenderBacklog;
        private readonly int _maxCaptureWait;

        // Single writer (audio thread), single reader (main thread).
        private readonly float[] _ring;
        private long _written;
        private long _read;

        private readonly float[] _render;
        private float[] _pending;
        private int _pendingCount;
        private float[] _output;

        /// <param name="minGainDb">Gain applied to the microphone even when the voice is already loud.</param>
        /// <param name="maxGainDb">Most gain a quiet voice can get.</param>
        public EchoCanceller(int captureSampleRate, int renderSampleRate, bool automaticGain, float minGainDb, float maxGainDb)
        {
            RenderSampleRate = renderSampleRate;
            _captureFrame = captureSampleRate / FramesPerSecond;
            _renderFrame = renderSampleRate / FramesPerSecond;
            _maxRenderBacklog = (int)(renderSampleRate * MaxRenderBacklogSeconds);
            _maxCaptureWait = (int)(captureSampleRate * MaxCaptureWaitSeconds);
            _ring = new float[renderSampleRate * RingSeconds];
            _render = new float[_renderFrame];
            _pending = new float[captureSampleRate];
            _output = new float[captureSampleRate];

            if (maxGainDb < minGainDb) throw new ArgumentException("The maximum gain is below the minimum gain");
            _handle = UoquitoquiEchoCancellerCreate(captureSampleRate, renderSampleRate, automaticGain, minGainDb, maxGainDb);
            if (_handle == IntPtr.Zero) throw new InvalidOperationException("Could not create the echo canceller");
        }

        /// <summary>Audio thread: interleaved audio on its way to the loudspeaker.</summary>
        public void WriteRender(float[] data, int channels)
        {
            var written = _written;
            var space = _ring.Length - (int)(written - Volatile.Read(ref _read));
            var frames = Math.Min(data.Length / channels, space);
            for (var frame = 0; frame < frames; frame++)
            {
                var sum = 0f;
                for (var channel = 0; channel < channels; channel++) sum += data[frame * channels + channel];
                _ring[(written + frame) % _ring.Length] = sum / channels;
            }
            Volatile.Write(ref _written, written + frames);
        }

        /// <summary>Starts pairing the two streams again, after the microphone was reopened.</summary>
        public void Reset()
        {
            Volatile.Write(ref _read, Volatile.Read(ref _written));
            _pendingCount = 0;
        }

        /// <summary>
        /// Main thread: mono microphone samples in, echo-free samples out. Returns whole frames,
        /// so a remainder stays inside until the next call. The result is valid until then.
        /// </summary>
        public ReadOnlySpan<float> Process(ReadOnlySpan<float> captured)
        {
            if (_pendingCount + captured.Length > _pending.Length)
            {
                Array.Resize(ref _pending, _pendingCount + captured.Length);
                _output = new float[_pending.Length];
            }
            captured.CopyTo(new Span<float>(_pending, _pendingCount, captured.Length));
            _pendingCount += captured.Length;

            var backlog = Volatile.Read(ref _written) - _read;
            if (backlog > _maxRenderBacklog) Volatile.Write(ref _read, _read + backlog - _maxRenderBacklog);

            var done = 0;
            while (_pendingCount - done >= _captureFrame)
            {
                if (!TakeRenderFrame(_pendingCount - done > _maxCaptureWait)) break;
                Check(UoquitoquiEchoCancellerRender(_handle, _render));

                Array.Copy(_pending, done, _output, done, _captureFrame);
                Check(UoquitoquiEchoCancellerCapture(_handle, ref _output[done]));
                done += _captureFrame;
            }

            _pendingCount -= done;
            Array.Copy(_pending, done, _pending, 0, _pendingCount);
            return new ReadOnlySpan<float>(_output, 0, done);
        }

        public void Dispose()
        {
            UoquitoquiEchoCancellerDestroy(_handle);
        }

        /// <summary>False when the reference for the next frame has not been played yet.</summary>
        private bool TakeRenderFrame(bool silenceWhenMissing)
        {
            var read = _read;
            if (Volatile.Read(ref _written) - read < _renderFrame)
            {
                if (!silenceWhenMissing) return false;
                Array.Clear(_render, 0, _renderFrame);
                return true;
            }
            for (var i = 0; i < _renderFrame; i++) _render[i] = _ring[(read + i) % _ring.Length];
            Volatile.Write(ref _read, read + _renderFrame);
            return true;
        }

        private static void Check(int error)
        {
            if (error != 0) throw new InvalidOperationException($"Echo canceller failed with error {error}");
        }

        [DllImport(Library)]
        private static extern IntPtr UoquitoquiEchoCancellerCreate(
            int captureSampleRate, int renderSampleRate, [MarshalAs(UnmanagedType.U1)] bool automaticGain, float minGainDb, float maxGainDb);

        [DllImport(Library)]
        private static extern void UoquitoquiEchoCancellerDestroy(IntPtr handle);

        [DllImport(Library)]
        private static extern int UoquitoquiEchoCancellerRender(IntPtr handle, float[] frame);

        [DllImport(Library)]
        private static extern int UoquitoquiEchoCancellerCapture(IntPtr handle, ref float frame);
    }
}
