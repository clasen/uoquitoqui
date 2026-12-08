using System;

namespace Uoquitoqui.Voice
{
    internal enum SdpType
    {
        Offer,
        Answer,
        Pranswer,
        Rollback,
    }

    internal enum LinkSignalingState
    {
        Stable,
        HaveLocalOffer,
        HaveLocalPranswer,
        HaveRemoteOffer,
        HaveRemotePranswer,
        Closed,
    }

    internal enum LinkIceState
    {
        New,
        Checking,
        Connected,
        Completed,
        Failed,
        Disconnected,
        Closed,
    }

    internal readonly struct SessionDescription
    {
        public readonly SdpType Type;
        public readonly string Sdp;

        public SessionDescription(SdpType type, string sdp)
        {
            Type = type;
            Sdp = sdp;
        }
    }

    internal readonly struct IceCandidate
    {
        public readonly string Candidate;
        public readonly string SdpMid;
        public readonly int SdpMLineIndex;

        public IceCandidate(string candidate, string sdpMid, int sdpMLineIndex)
        {
            Candidate = candidate;
            SdpMid = sdpMid;
            SdpMLineIndex = sdpMLineIndex;
        }
    }

    /// <summary>A WebRTC call that finishes later. It never throws: a failure is reported in <see cref="Error"/>.</summary>
    internal sealed class EngineOperation
    {
        public bool IsDone { get; private set; }
        /// <summary>Null when the operation succeeded.</summary>
        public string Error { get; private set; }
        public bool IsError => Error != null;
        /// <summary>The offer or answer that createOffer and createAnswer produced.</summary>
        public SessionDescription Description { get; private set; }

        public void Succeed(SessionDescription description = default)
        {
            Description = description;
            IsDone = true;
        }

        public void Fail(string error)
        {
            Error = error ?? throw new ArgumentNullException(nameof(error));
            IsDone = true;
        }

        public static EngineOperation Failed(string error)
        {
            var operation = new EngineOperation();
            operation.Fail(error);
            return operation;
        }
    }

    /// <summary>
    /// One peer connection that sends the local microphone and plays what the peer sends. Events
    /// are raised on the main thread, from <see cref="IVoiceEngine.Drain"/>.
    /// </summary>
    internal interface IPeerLink
    {
        event Action NegotiationNeeded;
        event Action<IceCandidate> CandidateFound;
        event Action<LinkIceState> IceStateChanged;

        LinkSignalingState SignalingState { get; }
        LinkIceState IceState { get; }
        /// <summary>Level of the voice received from the peer, 0 to 1.</summary>
        float Level { get; }

        EngineOperation CreateOffer();
        EngineOperation CreateAnswer();
        EngineOperation SetLocalDescription(SessionDescription description);
        EngineOperation SetRemoteDescription(SessionDescription description);
        EngineOperation AddIceCandidate(IceCandidate candidate);
        void RestartIce();
        void Close();
    }

    /// <summary>
    /// The WebRTC stack of the platform: it owns the microphone, the speaker and every peer
    /// connection. Nothing here throws; once the stack breaks, <see cref="Failed"/> is raised and
    /// every later call does nothing.
    /// </summary>
    internal interface IVoiceEngine : IDisposable
    {
        /// <summary>Raised once, from <see cref="Drain"/>, when the stack can no longer be used.</summary>
        event Action<string> Failed;

        bool Muted { get; set; }
        /// <summary>Level of the local microphone as sent to peers, 0 to 1.</summary>
        float LocalLevel { get; }

        IPeerLink CreatePeer(IceServerDto[] iceServers, bool relayOnly);
        /// <summary>Call once per frame: delivers what the stack reported since the last call.</summary>
        void Drain();
    }
}
