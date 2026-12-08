using System;
using System.Collections.Generic;

namespace Uoquitoqui.Voice.Tests
{
    /// <summary>A voice engine without WebRTC: links follow the signaling state machine and record their calls.</summary>
    internal sealed class FakeVoiceEngine : IVoiceEngine
    {
        public event Action<string> Failed
        {
            add { }
            remove { }
        }

        public readonly List<FakePeerLink> Links = new List<FakePeerLink>();
        public bool Muted { get; set; }
        public float LocalLevel => 0;

        public IPeerLink CreatePeer(IceServerDto[] iceServers, bool relayOnly)
        {
            var link = new FakePeerLink();
            Links.Add(link);
            return link;
        }

        public void Drain()
        {
        }

        public void Dispose()
        {
        }
    }

    internal sealed class FakePeerLink : IPeerLink
    {
        public event Action NegotiationNeeded;
        public event Action<IceCandidate> CandidateFound;
        public event Action<LinkIceState> IceStateChanged;

        public LinkSignalingState SignalingState { get; private set; } = LinkSignalingState.Stable;
        public LinkIceState IceState { get; private set; } = LinkIceState.New;
        public float Level => 0;

        public readonly List<string> Calls = new List<string>();
        public bool Closed { get; private set; }
        /// <summary>While set, operations stay unfinished until <see cref="Release"/>.</summary>
        public bool Hold;
        /// <summary>The next operation with this name fails.</summary>
        public string FailNext;

        private readonly Queue<Action> _held = new Queue<Action>();

        public EngineOperation CreateOffer() =>
            Start("createOffer", operation => operation.Succeed(new SessionDescription(SdpType.Offer, "local offer")));

        public EngineOperation CreateAnswer() =>
            Start("createAnswer", operation => operation.Succeed(new SessionDescription(SdpType.Answer, "local answer")));

        public EngineOperation SetLocalDescription(SessionDescription description) =>
            Start($"setLocal({Wire.Format(description.Type)})", operation =>
            {
                SignalingState = description.Type == SdpType.Offer
                    ? LinkSignalingState.HaveLocalOffer
                    : LinkSignalingState.Stable;
                operation.Succeed();
            });

        public EngineOperation SetRemoteDescription(SessionDescription description) =>
            Start($"setRemote({Wire.Format(description.Type)})", operation =>
            {
                SignalingState = description.Type == SdpType.Offer
                    ? LinkSignalingState.HaveRemoteOffer
                    : LinkSignalingState.Stable;
                operation.Succeed();
            });

        public EngineOperation AddIceCandidate(IceCandidate candidate) =>
            Start($"addIceCandidate({candidate.Candidate})", operation => operation.Succeed());

        public void RestartIce() => Calls.Add("restartIce");

        public void Close() => Closed = true;

        public void RaiseNegotiationNeeded() => NegotiationNeeded?.Invoke();
        public void RaiseCandidateFound(IceCandidate candidate) => CandidateFound?.Invoke(candidate);

        public void SetIceState(LinkIceState state)
        {
            IceState = state;
            IceStateChanged?.Invoke(state);
        }

        /// <summary>Finishes the oldest held operation.</summary>
        public void Release() => _held.Dequeue()();

        private EngineOperation Start(string call, Action<EngineOperation> finish)
        {
            Calls.Add(call);
            var operation = new EngineOperation();
            Action complete = () => finish(operation);
            if (FailNext != null && call.StartsWith(FailNext, StringComparison.Ordinal))
            {
                FailNext = null;
                complete = () => operation.Fail("forced failure");
            }
            if (Hold) _held.Enqueue(complete);
            else complete();
            return operation;
        }
    }
}
