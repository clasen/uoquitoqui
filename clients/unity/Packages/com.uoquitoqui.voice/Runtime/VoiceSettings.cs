using System;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>Operational settings of a <see cref="VoiceRoom"/>. Times are in seconds.</summary>
    [Serializable]
    public sealed class VoiceSettings
    {
        [Tooltip("WebSocket URL of the signaling server, for example wss://host/ws")]
        public string serverUrl = "ws://localhost:3000/ws";

        [Header("Signaling")]
        public float reconnectBaseDelay = 0.5f;
        public float reconnectMaxDelay = 10f;
        public float pingInterval = 5f;
        [Tooltip("No pong for this long means the socket is dead even if it still looks open.")]
        public float pongTimeout = 12f;

        [Header("Peer connections")]
        [Tooltip("How long a disconnected peer may recover on its own before an ICE restart.")]
        public float iceDisconnectedGrace = 3f;
        [Tooltip("A peer that is not connected after this long gets a brand new connection.")]
        public float iceRetryTimeout = 10f;

        [Header("Audio")]
        public int microphoneSampleRate = 48000;
        [Tooltip("A microphone that delivers no samples for this long is reopened.")]
        public float microphoneStallTimeout = 1f;
        [Tooltip("iOS and Android: bring a quiet or distant voice up to a common level, as browsers do.")]
        public bool microphoneAutomaticGain = true;
        [Tooltip("Automatic gain, in dB, applied even to a voice that is already loud.")]
        public float microphoneMinGain = 10f;
        [Tooltip("Most automatic gain, in dB, a quiet voice can get.")]
        public float microphoneMaxGain = 30f;
        public float speakingThreshold = 0.02f;
        [Tooltip("Android: how often the media volume is matched to the call volume and a headset change is picked up.")]
        public float volumeSyncInterval = 0.25f;
    }
}
