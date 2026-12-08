using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// The calls into the platform's WebRTC bridge. Peers and operations are named by integers
    /// chosen on this side. The bridge never calls back: what it has to report waits until
    /// <see cref="Poll"/>, so no native thread ever runs managed code.
    /// </summary>
    internal interface INativeVoiceBridge
    {
        /// <summary>Loads the WebRTC library and opens the audio devices. Returns null, or what went wrong.</summary>
        string Start();
        void Stop();
        void SetMuted(bool muted);
        void CreatePeer(int peer, string iceServersJson, bool relayOnly);
        void CreateOffer(int peer, int operation);
        void CreateAnswer(int peer, int operation);
        void SetLocalDescription(int peer, int operation, string type, string sdp);
        void SetRemoteDescription(int peer, int operation, string type, string sdp);
        void AddIceCandidate(int peer, int operation, string candidate, string sdpMid, int sdpMLineIndex);
        void RestartIce(int peer);
        void RequestLevels(int peer);
        void ClosePeer(int peer);
        /// <summary>A JSON <see cref="NativeEventBatch"/> with everything reported since the last call, or null.</summary>
        string Poll();
    }

    internal static class NativeEventKind
    {
        public const string Operation = "operation";
        public const string Negotiation = "negotiation";
        public const string Candidate = "candidate";
        public const string Ice = "ice";
        public const string Signaling = "signaling";
        public const string Levels = "levels";
        public const string Error = "error";
    }

    /// <summary>Every bridge event, flattened: fields that an event lacks keep their default.</summary>
    [Serializable]
    internal sealed class NativeEvent
    {
        public string kind;
        public int peer;
        public int operation;
        public bool ok;
        public string error;
        public string type;
        public string sdp;
        public string candidate;
        public string sdpMid;
        public int sdpMLineIndex;
        public string state;
        public float local;
        public float remote;
    }

    [Serializable]
    internal sealed class NativeEventBatch
    {
        public NativeEvent[] events;
    }

    [Serializable]
    internal sealed class IceServersPayload
    {
        public IceServerDto[] iceServers;
    }

    /// <summary>
    /// <see cref="IVoiceEngine"/> over a platform bridge. Every bridge call is contained: an
    /// exception turns the engine off and is reported through <see cref="Failed"/>.
    /// </summary>
    internal sealed class NativeVoiceEngine : IVoiceEngine
    {
        private sealed class Link : IPeerLink
        {
            public event Action NegotiationNeeded;
            public event Action<IceCandidate> CandidateFound;
            public event Action<LinkIceState> IceStateChanged;

            public LinkSignalingState SignalingState { get; set; } = LinkSignalingState.Stable;
            public LinkIceState IceState { get; set; } = LinkIceState.New;
            public float Level { get; set; }
            public float LocalLevel;

            public readonly int Handle;
            public readonly HashSet<int> Pending = new HashSet<int>();
            private readonly NativeVoiceEngine _engine;

            public Link(NativeVoiceEngine engine, int handle)
            {
                _engine = engine;
                Handle = handle;
            }

            public EngineOperation CreateOffer() =>
                _engine.Begin(this, "createOffer", operation => _engine._bridge.CreateOffer(Handle, operation));

            public EngineOperation CreateAnswer() =>
                _engine.Begin(this, "createAnswer", operation => _engine._bridge.CreateAnswer(Handle, operation));

            public EngineOperation SetLocalDescription(SessionDescription description) =>
                _engine.Begin(this, "setLocalDescription", operation =>
                    _engine._bridge.SetLocalDescription(Handle, operation, Wire.Format(description.Type), description.Sdp));

            public EngineOperation SetRemoteDescription(SessionDescription description) =>
                _engine.Begin(this, "setRemoteDescription", operation =>
                    _engine._bridge.SetRemoteDescription(Handle, operation, Wire.Format(description.Type), description.Sdp));

            public EngineOperation AddIceCandidate(IceCandidate candidate) =>
                _engine.Begin(this, "addIceCandidate", operation =>
                    _engine._bridge.AddIceCandidate(
                        Handle, operation, candidate.Candidate, candidate.SdpMid, candidate.SdpMLineIndex));

            public void RestartIce()
            {
                if (_engine.IsOpen(this)) _engine.Guard("restartIce", () => _engine._bridge.RestartIce(Handle));
            }

            public void Close() => _engine.Close(this);

            public void RaiseNegotiationNeeded() => NegotiationNeeded?.Invoke();
            public void RaiseCandidateFound(IceCandidate candidate) => CandidateFound?.Invoke(candidate);
            public void RaiseIceStateChanged(LinkIceState state) => IceStateChanged?.Invoke(state);
        }

        public event Action<string> Failed;

        private readonly INativeVoiceBridge _bridge;
        private readonly VoiceSettings _settings;
        private readonly Func<double> _clock;
        private readonly Dictionary<int, Link> _links = new Dictionary<int, Link>();
        private readonly Dictionary<int, EngineOperation> _operations = new Dictionary<int, EngineOperation>();
        private int _nextPeer = 1;
        private int _nextOperation = 1;
        private double _nextLevels;
        private bool _started;
        private bool _muted;
        private string _failure;
        private bool _failureReported;

        public NativeVoiceEngine(INativeVoiceBridge bridge, VoiceSettings settings, Func<double> clock)
        {
            _bridge = bridge;
            _settings = settings;
            _clock = clock;
        }

        private bool Usable => _started && _failure == null;

        /// <summary>The engine of the platform the app runs on, or null where voice is not available.</summary>
        public static NativeVoiceEngine ForThisPlatform(VoiceSettings settings)
        {
            Func<double> clock = () => Time.realtimeSinceStartupAsDouble;
#if UNITY_IOS && !UNITY_EDITOR
            return new NativeVoiceEngine(new IosVoiceBridge(), settings, clock);
#else
            if (Application.platform != RuntimePlatform.Android) return null;
            return new NativeVoiceEngine(new AndroidVoiceBridge(), settings, clock);
#endif
        }

        /// <summary>Returns null once the stack is running, or the reason it cannot run.</summary>
        public string Start()
        {
            if (_started) throw new InvalidOperationException("The voice engine was already started.");
            string error;
            try
            {
                error = _bridge.Start();
            }
            catch (Exception exception)
            {
                error = exception.Message;
            }
            if (error != null) return error;
            _started = true;
            Guard("setMuted", () => _bridge.SetMuted(_muted));
            return _failure;
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                if (Usable) Guard("setMuted", () => _bridge.SetMuted(value));
            }
        }

        public float LocalLevel => _muted || _links.Count == 0 ? 0 : _links.Values.Max(link => link.LocalLevel);

        public IPeerLink CreatePeer(IceServerDto[] iceServers, bool relayOnly)
        {
            var link = new Link(this, _nextPeer++);
            if (!Usable) return link;
            var json = JsonUtility.ToJson(new IceServersPayload { iceServers = iceServers });
            if (Guard("createPeer", () => _bridge.CreatePeer(link.Handle, json, relayOnly))) _links.Add(link.Handle, link);
            return link;
        }

        public void Drain()
        {
            if (Usable) Guard("poll", Deliver);
            if (Usable && _clock() >= _nextLevels)
            {
                _nextLevels = _clock() + _settings.levelPollInterval;
                foreach (var handle in _links.Keys.ToArray())
                {
                    if (!Guard("requestLevels", () => _bridge.RequestLevels(handle))) break;
                }
            }
            if (_failure == null || _failureReported) return;
            _failureReported = true;
            Failed?.Invoke(_failure);
        }

        public void Dispose()
        {
            if (!_started) return;
            _started = false;
            _links.Clear();
            Abandon("The voice engine was closed.");
            try
            {
                _bridge.Stop();
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"Voice engine stop failed: {exception.Message}");
            }
        }

        private void Deliver()
        {
            var json = _bridge.Poll();
            if (string.IsNullOrEmpty(json)) return;
            foreach (var nativeEvent in JsonUtility.FromJson<NativeEventBatch>(json).events)
            {
                if (!Usable) return;
                Handle(nativeEvent);
            }
        }

        private void Handle(NativeEvent nativeEvent)
        {
            if (nativeEvent.kind == NativeEventKind.Error)
            {
                Break(nativeEvent.error);
                return;
            }
            // Whatever a closed peer still had to say no longer matters.
            if (!_links.TryGetValue(nativeEvent.peer, out var link)) return;

            switch (nativeEvent.kind)
            {
                case NativeEventKind.Operation:
                    if (!_operations.Remove(nativeEvent.operation, out var operation)) return;
                    link.Pending.Remove(nativeEvent.operation);
                    link.SignalingState = Wire.ParseSignalingState(nativeEvent.state);
                    if (!nativeEvent.ok) operation.Fail(nativeEvent.error ?? "");
                    else if (string.IsNullOrEmpty(nativeEvent.type)) operation.Succeed();
                    else operation.Succeed(new SessionDescription(Wire.ParseSdpType(nativeEvent.type), nativeEvent.sdp));
                    break;
                case NativeEventKind.Negotiation:
                    link.RaiseNegotiationNeeded();
                    break;
                case NativeEventKind.Candidate:
                    link.RaiseCandidateFound(
                        new IceCandidate(nativeEvent.candidate, nativeEvent.sdpMid, nativeEvent.sdpMLineIndex));
                    break;
                case NativeEventKind.Ice:
                    link.IceState = Wire.ParseIceState(nativeEvent.state);
                    link.RaiseIceStateChanged(link.IceState);
                    break;
                case NativeEventKind.Signaling:
                    link.SignalingState = Wire.ParseSignalingState(nativeEvent.state);
                    break;
                case NativeEventKind.Levels:
                    link.LocalLevel = nativeEvent.local;
                    link.Level = nativeEvent.remote;
                    break;
                default:
                    throw new InvalidOperationException($"Unknown voice bridge event '{nativeEvent.kind}'.");
            }
        }

        private bool IsOpen(Link link) => Usable && _links.ContainsKey(link.Handle);

        private EngineOperation Begin(Link link, string step, Action<int> call)
        {
            if (!IsOpen(link)) return EngineOperation.Failed("The peer connection is closed.");
            var id = _nextOperation++;
            var operation = new EngineOperation();
            _operations.Add(id, operation);
            link.Pending.Add(id);
            if (!Guard(step, () => call(id))) return EngineOperation.Failed(_failure);
            return operation;
        }

        private void Close(Link link)
        {
            if (!_links.Remove(link.Handle)) return;
            foreach (var id in link.Pending)
            {
                if (_operations.Remove(id, out var operation)) operation.Fail("The peer connection was closed.");
            }
            link.Pending.Clear();
            if (Usable) Guard("closePeer", () => _bridge.ClosePeer(link.Handle));
        }

        /// <summary>Runs one bridge call. Whatever it throws turns the engine off instead of escaping.</summary>
        private bool Guard(string step, Action call)
        {
            try
            {
                call();
                return _failure == null;
            }
            catch (Exception exception)
            {
                Break($"Voice engine {step} failed: {exception.Message}");
                return false;
            }
        }

        private void Break(string reason)
        {
            if (_failure != null) return;
            _failure = string.IsNullOrEmpty(reason) ? "The voice engine failed." : reason;
            Abandon(_failure);
        }

        private void Abandon(string reason)
        {
            foreach (var operation in _operations.Values) operation.Fail(reason);
            _operations.Clear();
            foreach (var link in _links.Values) link.Pending.Clear();
        }
    }

    /// <summary>Names shared with the native bridges; they are the ones the WebRTC specification uses.</summary>
    internal static class Wire
    {
        public static string Format(SdpType type)
        {
            switch (type)
            {
                case SdpType.Offer: return "offer";
                case SdpType.Answer: return "answer";
                case SdpType.Pranswer: return "pranswer";
                case SdpType.Rollback: return "rollback";
                default: throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        public static SdpType ParseSdpType(string type)
        {
            switch (type)
            {
                case "offer": return SdpType.Offer;
                case "answer": return SdpType.Answer;
                case "pranswer": return SdpType.Pranswer;
                case "rollback": return SdpType.Rollback;
                default: throw new ArgumentException($"Unknown SDP type '{type}'");
            }
        }

        public static LinkSignalingState ParseSignalingState(string state)
        {
            switch (state)
            {
                case "stable": return LinkSignalingState.Stable;
                case "have-local-offer": return LinkSignalingState.HaveLocalOffer;
                case "have-local-pranswer": return LinkSignalingState.HaveLocalPranswer;
                case "have-remote-offer": return LinkSignalingState.HaveRemoteOffer;
                case "have-remote-pranswer": return LinkSignalingState.HaveRemotePranswer;
                case "closed": return LinkSignalingState.Closed;
                default: throw new ArgumentException($"Unknown signaling state '{state}'");
            }
        }

        public static LinkIceState ParseIceState(string state)
        {
            switch (state)
            {
                case "new": return LinkIceState.New;
                case "checking": return LinkIceState.Checking;
                case "connected": return LinkIceState.Connected;
                case "completed": return LinkIceState.Completed;
                case "failed": return LinkIceState.Failed;
                case "disconnected": return LinkIceState.Disconnected;
                case "closed": return LinkIceState.Closed;
                default: throw new ArgumentException($"Unknown ICE state '{state}'");
            }
        }
    }
}
