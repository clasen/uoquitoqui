using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    public enum PeerStatus
    {
        Connecting,
        Connected,
        Reconnecting,
    }

    /// <summary>
    /// One peer connection per room member. A peer is only torn down when the server says the
    /// member left; every other failure is retried forever (ICE restart, then a new connection).
    /// Mirrors clients/web/src/mesh.ts.
    /// </summary>
    internal sealed class VoiceMesh
    {
        /// <summary>
        /// One peer connection and the queue that runs its operations one at a time. WebRTC calls
        /// finish later, so the queue is what keeps negotiation steps in order. Each operation
        /// yields the <see cref="EngineOperation"/> it is waiting for.
        /// </summary>
        private sealed class Link
        {
            public IPeerLink Connection;
            public readonly Queue<Func<IEnumerator<EngineOperation>>> Operations =
                new Queue<Func<IEnumerator<EngineOperation>>>();
            public IEnumerator<EngineOperation> Current;
            public EngineOperation Waiting;
            public bool Running;
            // Native callbacks can deliver candidates before Tick resumes SetLocalDescription.
            public List<CandidateSignal> PendingCandidates;
            /// <summary>Set while an offer from the peer is being ignored, with its candidates.</summary>
            public bool IgnoringOffer;
        }

        private sealed class Peer
        {
            public string Id;
            /// <summary>The polite side yields when both sides offer at once.</summary>
            public bool Polite;
            public int Generation;
            public Link Link;
            public bool EverConnected;
            public PeerStatus Status;
            public double? DisconnectDeadline;
            public double? RetryDeadline;
        }

        public event Action<string, PeerStatus> StatusChanged;

        private readonly VoiceSettings _settings;
        private readonly IVoiceEngine _engine;
        private readonly Action<object> _send;
        private readonly Func<double> _clock;
        private readonly Dictionary<string, Peer> _peers = new Dictionary<string, Peer>();
        private readonly Dictionary<string, double> _awaitingRejoin = new Dictionary<string, double>();
        private string _selfId = "";
        private string _epoch;
        private IceServerDto[] _iceServers = Array.Empty<IceServerDto>();
        private bool _relayOnly;
        private bool _dtx;
        private int _ptime;

        public VoiceMesh(VoiceSettings settings, IVoiceEngine engine, Action<object> send, Func<double> clock)
        {
            _settings = settings;
            _engine = engine;
            _send = send;
            _clock = clock;
        }

        private double Now => _clock();

        public void HandleJoined(ServerMessage message, bool socketChanged)
        {
            var serverRestarted = _epoch != null && _epoch != message.epoch;
            var sessionExpired = _epoch != null && !serverRestarted && !message.resumed;
            _epoch = message.epoch;
            _selfId = message.peerId;
            _iceServers = message.iceServers;
            _relayOnly = message.iceTransportPolicy switch
            {
                null or "" or "all" => false,
                "relay" => true,
                _ => throw new InvalidOperationException(
                    $"Unknown iceTransportPolicy '{message.iceTransportPolicy}' in joined message."),
            };
            // JsonUtility reads a missing audio object as a zero packet time.
            if (message.audio == null || message.audio.ptime <= 0)
            {
                throw new InvalidOperationException("The joined message carries no audio settings.");
            }
            _dtx = message.audio.dtx;
            _ptime = message.audio.ptime;
            var present = new HashSet<string>(message.members.Select(member => member.peerId));

            foreach (var id in _peers.Keys.ToArray())
            {
                if (sessionExpired)
                {
                    // The others dropped their side when the server announced our exit.
                    Remove(id);
                }
                else if (!present.Contains(id))
                {
                    // After a restart the snapshot only lists whoever rejoined first: wait for the rest.
                    if (serverRestarted) _awaitingRejoin[id] = Now + message.resumeGraceMs / 1000.0;
                    else Remove(id);
                }
            }
            if (socketChanged)
            {
                // Members still missing after a restart are resynced when they rejoin.
                foreach (var peer in _peers.Values.ToArray())
                {
                    if (present.Contains(peer.Id)) Resync(peer, true);
                }
            }
            foreach (var id in present) Add(id);
        }

        public void Add(string peerId)
        {
            _peers.TryGetValue(peerId, out var existing);
            if (_awaitingRejoin.Remove(peerId) && existing != null) Resync(existing, true);
            if (existing != null) return;

            var peer = new Peer
            {
                Id = peerId,
                Polite = string.CompareOrdinal(_selfId, peerId) < 0,
            };
            _peers.Add(peerId, peer);
            Open(peer, 0);
        }

        public void Remove(string peerId)
        {
            _awaitingRejoin.Remove(peerId);
            if (!_peers.TryGetValue(peerId, out var peer)) return;
            _peers.Remove(peerId);
            CloseLink(peer);
        }

        /// <summary>The member's signaling socket came back: signals lost meanwhile must be redone.</summary>
        public void MemberReconnected(string peerId)
        {
            if (_peers.TryGetValue(peerId, out var peer)) Resync(peer, false);
        }

        public void HandleSignal(string from, IncomingSignalDto data)
        {
            if (!_peers.TryGetValue(from, out var peer) || data.generation < peer.Generation) return;
            if (data.generation > peer.Generation) Open(peer, data.generation);
            var link = peer.Link;

            if (data.description != null && !string.IsNullOrEmpty(data.description.type))
            {
                var description = new SessionDescription(
                    Wire.ParseSdpType(data.description.type),
                    SdpAudio.Apply(data.description.sdp, _dtx, _ptime));
                Enqueue(link, () => ApplyDescription(peer, link, description));
            }
            else if (data.candidate != null && !string.IsNullOrEmpty(data.candidate.candidate))
            {
                var candidate = data.candidate;
                Enqueue(link, () => AddCandidate(link, candidate));
            }
        }

        /// <summary>Call once per frame to continue pending operations and run the recovery timers.</summary>
        public void Tick()
        {
            var now = Now;
            foreach (var peer in _peers.Values.ToArray())
            {
                Run(peer.Link);
                if (peer.DisconnectDeadline <= now) RestartIce(peer);
                if (peer.RetryDeadline <= now) Open(peer, peer.Generation + 1);
            }
            foreach (var id in _awaitingRejoin.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToArray())
            {
                Remove(id);
            }
        }

        public PeerStatus GetStatus(string peerId)
        {
            return _peers.TryGetValue(peerId, out var peer) ? peer.Status : PeerStatus.Connecting;
        }

        /// <summary>Level of the voice currently received from the peer.</summary>
        public float GetLevel(string peerId)
        {
            return _peers.TryGetValue(peerId, out var peer) ? peer.Link.Connection.Level : 0;
        }

        public void Close()
        {
            foreach (var id in _peers.Keys.ToArray()) Remove(id);
            _awaitingRejoin.Clear();
        }

        /// <summary>Replaces the peer's connection with a fresh one at the given generation.</summary>
        private void Open(Peer peer, int generation)
        {
            if (peer.Link != null) CloseLink(peer);
            peer.Generation = generation;

            var connection = _engine.CreatePeer(_iceServers, _relayOnly);
            var link = new Link { Connection = connection };
            peer.Link = link;

            connection.NegotiationNeeded += () =>
            {
                if (peer.Link == link) Enqueue(link, () => Negotiate(peer, link));
            };
            connection.CandidateFound += candidate =>
            {
                if (peer.Link != link) return;
                var signal = new CandidateSignal
                {
                    to = peer.Id,
                    data = new CandidateSignal.Data
                    {
                        generation = peer.Generation,
                        candidate = new CandidateDto
                        {
                            candidate = candidate.Candidate,
                            sdpMid = candidate.SdpMid,
                            sdpMLineIndex = candidate.SdpMLineIndex,
                        },
                    },
                };
                if (link.PendingCandidates != null) link.PendingCandidates.Add(signal);
                else _send(signal);
            };
            connection.IceStateChanged += state => OnIceState(peer, link, state);

            SetStatus(peer, peer.EverConnected ? PeerStatus.Reconnecting : PeerStatus.Connecting);
            peer.RetryDeadline = Now + _settings.iceRetryTimeout;
        }

        private void OnIceState(Peer peer, Link link, LinkIceState state)
        {
            if (peer.Link != link) return;
            switch (state)
            {
                case LinkIceState.Connected:
                case LinkIceState.Completed:
                    peer.DisconnectDeadline = null;
                    peer.RetryDeadline = null;
                    peer.EverConnected = true;
                    SetStatus(peer, PeerStatus.Connected);
                    break;
                case LinkIceState.Disconnected:
                    SetStatus(peer, PeerStatus.Reconnecting);
                    peer.DisconnectDeadline ??= Now + _settings.iceDisconnectedGrace;
                    break;
                case LinkIceState.Failed:
                    SetStatus(peer, PeerStatus.Reconnecting);
                    RestartIce(peer);
                    break;
            }
        }

        private void RestartIce(Peer peer)
        {
            peer.DisconnectDeadline = null;
            peer.Link.Connection.RestartIce();
            peer.RetryDeadline ??= Now + _settings.iceRetryTimeout;
        }

        /// <summary>
        /// Brings a peer back in step after signals may have been lost. A healthy connection only
        /// refreshes its routes when our own network may have changed; anything else starts over.
        /// </summary>
        private void Resync(Peer peer, bool localNetworkMayHaveChanged)
        {
            var connection = peer.Link.Connection;
            var healthy = IsConnected(connection.IceState)
                && connection.SignalingState == LinkSignalingState.Stable;
            if (!healthy) Open(peer, peer.Generation + 1);
            else if (localNetworkMayHaveChanged) connection.RestartIce();
        }

        private IEnumerator<EngineOperation> Negotiate(Peer peer, Link link)
        {
            var connection = link.Connection;
            // An offer is already out; libwebrtc asks again once the exchange settles.
            if (connection.SignalingState != LinkSignalingState.Stable) yield break;

            var offer = connection.CreateOffer();
            yield return offer;
            if (Failed(offer, "createOffer")) yield break;

            foreach (var step in PublishDescription(peer, link, offer.Description)) yield return step;
        }

        private IEnumerator<EngineOperation> ApplyDescription(Peer peer, Link link, SessionDescription description)
        {
            var connection = link.Connection;

            if (description.Type == SdpType.Answer)
            {
                if (connection.SignalingState != LinkSignalingState.HaveLocalOffer) yield break;
                var setAnswer = connection.SetRemoteDescription(description);
                yield return setAnswer;
                Failed(setAnswer, "setRemoteDescription(answer)");
                yield break;
            }

            if (description.Type != SdpType.Offer) yield break;

            if (connection.SignalingState != LinkSignalingState.Stable)
            {
                // Both sides offered at once: the impolite side keeps its offer, the polite one yields.
                if (!peer.Polite)
                {
                    link.IgnoringOffer = true;
                    yield break;
                }
                var undo = connection.SetLocalDescription(new SessionDescription(SdpType.Rollback, ""));
                yield return undo;
                if (Failed(undo, "setLocalDescription(rollback)")) yield break;
            }
            link.IgnoringOffer = false;

            var setOffer = connection.SetRemoteDescription(description);
            yield return setOffer;
            if (Failed(setOffer, "setRemoteDescription(offer)")) yield break;

            var answer = connection.CreateAnswer();
            yield return answer;
            if (Failed(answer, "createAnswer")) yield break;

            foreach (var step in PublishDescription(peer, link, answer.Description)) yield return step;
        }

        private static IEnumerator<EngineOperation> AddCandidate(Link link, CandidateDto dto)
        {
            var added = link.Connection.AddIceCandidate(
                new IceCandidate(dto.candidate, dto.sdpMid, dto.sdpMLineIndex));
            yield return added;
            if (added.IsError && !link.IgnoringOffer) Debug.LogWarning($"ICE candidate rejected: {dto.candidate}");
        }

        private IEnumerable<EngineOperation> PublishDescription(Peer peer, Link link, SessionDescription description)
        {
            var candidates = new List<CandidateSignal>();
            link.PendingCandidates = candidates;
            var setLocal = link.Connection.SetLocalDescription(description);
            yield return setLocal;
            link.PendingCandidates = null;
            var type = Wire.Format(description.Type);
            if (Failed(setLocal, $"setLocalDescription({type})")) yield break;

            _send(new DescriptionSignal
            {
                to = peer.Id,
                data = new DescriptionSignal.Data
                {
                    generation = peer.Generation,
                    description = new DescriptionDto
                    {
                        type = type,
                        sdp = description.Sdp,
                    },
                },
            });
            foreach (var candidate in candidates) _send(candidate);
        }

        private static void Enqueue(Link link, Func<IEnumerator<EngineOperation>> operation)
        {
            link.Operations.Enqueue(operation);
            Run(link);
        }

        /// <summary>Advances the link's operations until one has to wait or none is left.</summary>
        private static void Run(Link link)
        {
            // An operation can enqueue another one while it runs.
            if (link.Running) return;
            link.Running = true;
            try
            {
                while (link.Waiting == null || link.Waiting.IsDone)
                {
                    link.Waiting = null;
                    if (link.Current == null)
                    {
                        if (link.Operations.Count == 0) return;
                        link.Current = link.Operations.Dequeue()();
                    }
                    if (link.Current.MoveNext()) link.Waiting = link.Current.Current;
                    else link.Current = null;
                }
            }
            finally
            {
                link.Running = false;
            }
        }

        private void CloseLink(Peer peer)
        {
            var link = peer.Link;
            peer.Link = null;
            peer.DisconnectDeadline = null;
            peer.RetryDeadline = null;
            link.Operations.Clear();
            link.Current = null;
            link.Waiting = null;
            link.Connection.Close();
        }

        private void SetStatus(Peer peer, PeerStatus status)
        {
            peer.Status = status;
            StatusChanged?.Invoke(peer.Id, status);
        }

        private static bool Failed(EngineOperation operation, string step)
        {
            // The retry timer replaces a connection that never settles.
            if (operation.IsError) Debug.LogWarning($"WebRTC {step} failed: {operation.Error}");
            return operation.IsError;
        }

        private static bool IsConnected(LinkIceState state)
        {
            return state == LinkIceState.Connected || state == LinkIceState.Completed;
        }
    }
}
