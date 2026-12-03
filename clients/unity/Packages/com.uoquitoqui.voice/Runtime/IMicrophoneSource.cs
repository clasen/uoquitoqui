using System;

namespace Uoquitoqui.Voice
{
    /// <summary>One way of capturing the microphone. <see cref="MicrophoneInput"/> owns exactly one.</summary>
    internal interface IMicrophoneSource
    {
        /// <summary>False before <see cref="Open"/>, after <see cref="Close"/> and once the device is lost.</summary>
        bool IsRecording { get; }
        int Channels { get; }
        int SampleRate { get; }

        /// <summary>Starts capturing. Throws <see cref="InvalidOperationException"/> when the device cannot be opened.</summary>
        void Open(string device);

        /// <summary>Interleaved samples captured since the last call. Valid until the next call.</summary>
        ReadOnlySpan<float> Read();

        void Close();
    }
}
