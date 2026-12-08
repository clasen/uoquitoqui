using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>Calls Plugins/Android/VoiceBridge.java, which wraps the WebRTC library for Android.</summary>
    internal sealed class AndroidVoiceBridge : INativeVoiceBridge
    {
        private AndroidJavaObject _bridge;

        public string Start()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                _bridge = new AndroidJavaObject("com.uoquitoqui.voice.VoiceBridge");
                return _bridge.Call<string>("start", activity);
            }
        }

        public void Stop()
        {
            if (_bridge == null) return;
            using (_bridge) _bridge.Call("stop");
            _bridge = null;
        }

        public void SetMuted(bool muted) => _bridge.Call("setMuted", muted);

        public void CreatePeer(int peer, string iceServersJson, bool relayOnly) =>
            _bridge.Call("createPeer", peer, iceServersJson, relayOnly);

        public void CreateOffer(int peer, int operation) => _bridge.Call("createOffer", peer, operation);

        public void CreateAnswer(int peer, int operation) => _bridge.Call("createAnswer", peer, operation);

        public void SetLocalDescription(int peer, int operation, string type, string sdp) =>
            _bridge.Call("setLocalDescription", peer, operation, type, sdp);

        public void SetRemoteDescription(int peer, int operation, string type, string sdp) =>
            _bridge.Call("setRemoteDescription", peer, operation, type, sdp);

        public void AddIceCandidate(int peer, int operation, string candidate, string sdpMid, int sdpMLineIndex) =>
            _bridge.Call("addIceCandidate", peer, operation, candidate, sdpMid ?? "", sdpMLineIndex);

        public void RestartIce(int peer) => _bridge.Call("restartIce", peer);

        public void RequestLevels(int peer) => _bridge.Call("requestLevels", peer);

        public void ClosePeer(int peer) => _bridge.Call("closePeer", peer);

        public string Poll() => _bridge.Call<string>("poll");
    }
}
