#if UNITY_IOS && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;

namespace Uoquitoqui.Voice
{
    /// <summary>Calls Plugins/iOS/UoquitoquiVoiceBridge.mm, which wraps the WebRTC framework for iOS.</summary>
    internal sealed class IosVoiceBridge : INativeVoiceBridge
    {
        public string Start() => TakeString(UoquitoquiVoiceStart());

        public void Stop() => UoquitoquiVoiceStop();

        public void SetMuted(bool muted) => UoquitoquiVoiceSetMuted(muted);

        public void CreatePeer(int peer, string iceServersJson, bool relayOnly) =>
            UoquitoquiVoiceCreatePeer(peer, iceServersJson, relayOnly);

        public void CreateOffer(int peer, int operation) => UoquitoquiVoiceCreateOffer(peer, operation);

        public void CreateAnswer(int peer, int operation) => UoquitoquiVoiceCreateAnswer(peer, operation);

        public void SetLocalDescription(int peer, int operation, string type, string sdp) =>
            UoquitoquiVoiceSetLocalDescription(peer, operation, type, sdp);

        public void SetRemoteDescription(int peer, int operation, string type, string sdp) =>
            UoquitoquiVoiceSetRemoteDescription(peer, operation, type, sdp);

        public void AddIceCandidate(int peer, int operation, string candidate, string sdpMid, int sdpMLineIndex) =>
            UoquitoquiVoiceAddIceCandidate(peer, operation, candidate, sdpMid ?? "", sdpMLineIndex);

        public void RestartIce(int peer) => UoquitoquiVoiceRestartIce(peer);

        public void RequestLevels(int peer) => UoquitoquiVoiceRequestLevels(peer);

        public void ClosePeer(int peer) => UoquitoquiVoiceClosePeer(peer);

        public string Poll() => TakeString(UoquitoquiVoicePoll());

        /// <summary>Copies a string the bridge allocated and frees it.</summary>
        private static string TakeString(IntPtr text)
        {
            if (text == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUTF8(text);
            }
            finally
            {
                UoquitoquiVoiceFree(text);
            }
        }

        [DllImport("__Internal")]
        private static extern IntPtr UoquitoquiVoiceStart();

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceStop();

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceFree(IntPtr text);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceSetMuted([MarshalAs(UnmanagedType.I1)] bool muted);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceCreatePeer(
            int peer, string iceServersJson, [MarshalAs(UnmanagedType.I1)] bool relayOnly);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceCreateOffer(int peer, int operation);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceCreateAnswer(int peer, int operation);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceSetLocalDescription(int peer, int operation, string type, string sdp);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceSetRemoteDescription(int peer, int operation, string type, string sdp);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceAddIceCandidate(
            int peer, int operation, string candidate, string sdpMid, int sdpMLineIndex);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceRestartIce(int peer);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceRequestLevels(int peer);

        [DllImport("__Internal")]
        private static extern void UoquitoquiVoiceClosePeer(int peer);

        [DllImport("__Internal")]
        private static extern IntPtr UoquitoquiVoicePoll();
    }
}
#endif
