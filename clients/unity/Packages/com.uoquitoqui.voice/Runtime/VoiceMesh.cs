using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Unity.WebRTC;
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
    /// One RTCPeerConnection per room member. A peer is only torn down when the server says the
    /// member left; every other failure is retried forever (ICE restart, then a new connection).
    /// Mirrors clients/web/src/mesh.ts.
    /// </summary>
    internal sealed class VoiceMesh
    {
        /// <summary>
        /// One RTCPeerConnection and the queue that runs its operations one at a time. Unity's
        /// WebRTC calls are coroutines, so the queue is what keeps negotiation steps in order.
        /// </summary>
        private sealed class Link
        {
            public RTCPeerConnection Connection;
            public readonly Queue<Func<IEnumerator>> Operations = new Queue<Func<IEnumerator>>();
            public Coroutine Runner;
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
            public AudioSource Audio;
        }

        // libwebrtc ignores the SDP of a rollback, but Unity's wrapper rejects an empty one.
        private const string RollbackSdp = "rollback";

        public event Action<string, PeerStatus> StatusChanged;

        private readonly MonoBehaviour _host;
        private readonly VoiceSettings _settings;
        private readonly AudioStreamTrack _localTrack;
        private readonly Action<object> _send;
        private readonly Dictionary<string, Peer> _peers = new Dictionary<string, Peer>();
        private readonly Dictionary<string, double> _awaitingRejoin = new Dictionary<string, double>();
        private readonly float[] _levelSamples = new float[256];
        private string _selfId = "";
        private string _epoch;
        private RTCIceServer[] _iceServers = Array.Empty<RTCIceServer>();
        private RTCIceTransportPolicy _iceTransportPolicy = RTCIceTransportPolicy.All;
        private bool _dtx;
        private int _ptime;

        public VoiceMesh(MonoBehaviour host, VoiceSettings settings, AudioStreamTrack localTrack, Action<object> send)
        {
            _host = host;
            _settings = settings;
            _localTrack = localTrack;
            _send = send;
        }

        private static double Now => Time.realtimeSinceStartupAsDouble;

        public void HandleJoined(ServerMessage message, bool socketChanged)
        {
            var serverRestarted = _epoch != null && _epoch != message.epoch;
            var sessionExpired = _epoch != null && !serverRestarted && !message.resumed;
            _epoch = message.epoch;
            _selfId = message.peerId;
            _iceServers = message.iceServers
                .Select(server => new RTCIceServer
                {
                    urls = server.urls,
                    username = server.username,
                    credential = server.credential,
                })
                .ToArray();
            _iceTransportPolicy = message.iceTransportPolicy switch
            {
                null or "" or "all" => RTCIceTransportPolicy.All,
                "relay" => RTCIceTransportPolicy.Relay,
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

            var audioObject = new GameObject($"Voice {peerId}");
            audioObject.transform.SetParent(_host.transform, false);
            var audio = audioObject.AddComponent<AudioSource>();
            audio.loop = true;

            var peer = new Peer
            {
                Id = peerId,
                Polite = string.CompareOrdinal(_selfId, peerId) < 0,
                Audio = audio,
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
            UnityEngine.Object.Destroy(peer.Audio.gameObject);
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
                var description = new RTCSessionDescription
                {
                    type = ParseSdpType(data.description.type),
                    sdp = SdpAudio.Apply(data.description.sdp, _dtx, _ptime),
                };
                Enqueue(link, () => ApplyDescription(peer, link, description));
            }
            else if (data.candidate != null && !string.IsNullOrEmpty(data.candidate.candidate))
            {
                var candidate = data.candidate;
                Enqueue(link, () => AddCandidate(link, candidate));
            }
        }

        /// <summary>Call once per frame to run the recovery timers.</summary>
        public void Tick()
        {
            var now = Now;
            foreach (var peer in _peers.Values.ToArray())
            {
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

        /// <summary>RMS of what the peer's audio source is currently playing.</summary>
        public float GetLevel(string peerId)
        {
            if (!_peers.TryGetValue(peerId, out var peer) || !peer.Audio.isPlaying) return 0;
            peer.Audio.GetOutputData(_levelSamples, 0);
            var sum = 0f;
            foreach (var sample in _levelSamples) sum += sample * sample;
            return Mathf.Sqrt(sum / _levelSamples.Length);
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

            var configuration = new RTCConfiguration
            {
                iceServers = _iceServers,
                iceTransportPolicy = _iceTransportPolicy,
            };
            var connection = new RTCPeerConnection(ref configuration);
            var link = new Link { Connection = connection };
            peer.Link = link;

            connection.OnNegotiationNeeded = () => Enqueue(link, () => Negotiate(peer, link));
            connection.OnIceCandidate = candidate => _send(new CandidateSignal
            {
                to = peer.Id,
                data = new CandidateSignal.Data
                {
                    generation = peer.Generation,
                    candidate = new CandidateDto
                    {
                        candidate = candidate.Candidate,
                        sdpMid = candidate.SdpMid,
                        sdpMLineIndex = candidate.SdpMLineIndex ?? 0,
                    },
                },
            });
            connection.OnTrack = trackEvent =>
            {
                if (!(trackEvent.Track is AudioStreamTrack remote)) return;
                peer.Audio.SetTrack(remote);
                peer.Audio.Play();
            };
            connection.OnIceConnectionChange = state => OnIceState(peer, link, state);
            connection.AddTrack(_localTrack);

            SetStatus(peer, peer.EverConnected ? PeerStatus.Reconnecting : PeerStatus.Connecting);
            peer.RetryDeadline = Now + _settings.iceRetryTimeout;
        }

        private void OnIceState(Peer peer, Link link, RTCIceConnectionState state)
        {
            if (peer.Link != link) return;
            switch (state)
            {
                case RTCIceConnectionState.Connected:
                case RTCIceConnectionState.Completed:
                    peer.DisconnectDeadline = null;
                    peer.RetryDeadline = null;
                    peer.EverConnected = true;
                    SetStatus(peer, PeerStatus.Connected);
                    break;
                case RTCIceConnectionState.Disconnected:
                    SetStatus(peer, PeerStatus.Reconnecting);
                    peer.DisconnectDeadline ??= Now + _settings.iceDisconnectedGrace;
                    break;
                case RTCIceConnectionState.Failed:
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
            var healthy = IsConnected(connection.IceConnectionState)
                && connection.SignalingState == RTCSignalingState.Stable;
            if (!healthy) Open(peer, peer.Generation + 1);
            else if (localNetworkMayHaveChanged) connection.RestartIce();
        }

        private IEnumerator Negotiate(Peer peer, Link link)
        {
            var connection = link.Connection;
            // An offer is already out; libwebrtc asks again once the exchange settles.
            if (connection.SignalingState != RTCSignalingState.Stable) yield break;

            var offer = connection.CreateOffer();
            yield return offer;
            if (Failed(offer, "createOffer")) yield break;

            var description = offer.Desc;
            var setLocal = connection.SetLocalDescription(ref description);
            yield return setLocal;
            if (Failed(setLocal, "setLocalDescription(offer)")) yield break;

            SendDescription(peer, description);
        }

        private IEnumerator ApplyDescription(Peer peer, Link link, RTCSessionDescription description)
        {
            var connection = link.Connection;

            if (description.type == RTCSdpType.Answer)
            {
                if (connection.SignalingState != RTCSignalingState.HaveLocalOffer) yield break;
                var setAnswer = connection.SetRemoteDescription(ref description);
                yield return setAnswer;
                Failed(setAnswer, "setRemoteDescription(answer)");
                yield break;
            }

            if (description.type != RTCSdpType.Offer) yield break;

            if (connection.SignalingState != RTCSignalingState.Stable)
            {
                // Both sides offered at once: the impolite side keeps its offer, the polite one yields.
                if (!peer.Polite)
                {
                    link.IgnoringOffer = true;
                    yield break;
                }
                var rollback = new RTCSessionDescription { type = RTCSdpType.Rollback, sdp = RollbackSdp };
                var undo = connection.SetLocalDescription(ref rollback);
                yield return undo;
                if (Failed(undo, "setLocalDescription(rollback)")) yield break;
            }
            link.IgnoringOffer = false;

            var setOffer = connection.SetRemoteDescription(ref description);
            yield return setOffer;
            if (Failed(setOffer, "setRemoteDescription(offer)")) yield break;

            var answer = connection.CreateAnswer();
            yield return answer;
            if (Failed(answer, "createAnswer")) yield break;

            var local = answer.Desc;
            var setLocal = connection.SetLocalDescription(ref local);
            yield return setLocal;
            if (Failed(setLocal, "setLocalDescription(answer)")) yield break;

            SendDescription(peer, local);
        }

        private static IEnumerator AddCandidate(Link link, CandidateDto dto)
        {
            var candidate = new RTCIceCandidate(new RTCIceCandidateInit
            {
                candidate = dto.candidate,
                sdpMid = dto.sdpMid,
                sdpMLineIndex = dto.sdpMLineIndex,
            });
            var added = link.Connection.AddIceCandidate(candidate);
            if (!added && !link.IgnoringOffer) Debug.LogWarning($"ICE candidate rejected: {dto.candidate}");
            yield break;
        }

        private void SendDescription(Peer peer, RTCSessionDescription description)
        {
            _send(new DescriptionSignal
            {
                to = peer.Id,
                data = new DescriptionSignal.Data
                {
                    generation = peer.Generation,
                    description = new DescriptionDto
                    {
                        type = description.type.ToString().ToLowerInvariant(),
                        sdp = description.sdp,
                    },
                },
            });
        }

        private void Enqueue(Link link, Func<IEnumerator> operation)
        {
            link.Operations.Enqueue(operation);
            link.Runner ??= _host.StartCoroutine(Run(link));
        }

        private static IEnumerator Run(Link link)
        {
            while (link.Operations.Count > 0) yield return link.Operations.Dequeue()();
            link.Runner = null;
        }

        private void CloseLink(Peer peer)
        {
            var link = peer.Link;
            peer.Link = null;
            peer.DisconnectDeadline = null;
            peer.RetryDeadline = null;
            // The runner may be parked on an operation that a closed connection never completes.
            if (link.Runner != null) _host.StopCoroutine(link.Runner);
            link.Operations.Clear();

            var connection = link.Connection;
            connection.OnNegotiationNeeded = null;
            connection.OnIceCandidate = null;
            connection.OnTrack = null;
            connection.OnIceConnectionChange = null;
            connection.Close();
            connection.Dispose();
        }

        private void SetStatus(Peer peer, PeerStatus status)
        {
            peer.Status = status;
            StatusChanged?.Invoke(peer.Id, status);
        }

        private static bool Failed(AsyncOperationBase operation, string step)
        {
            // The retry timer replaces a connection that never settles.
            if (operation.IsError) Debug.LogWarning($"WebRTC {step} failed: {operation.Error.message}");
            return operation.IsError;
        }

        private static bool IsConnected(RTCIceConnectionState state)
        {
            return state == RTCIceConnectionState.Connected || state == RTCIceConnectionState.Completed;
        }

        private static RTCSdpType ParseSdpType(string type)
        {
            switch (type)
            {
                case "offer": return RTCSdpType.Offer;
                case "answer": return RTCSdpType.Answer;
                case "pranswer": return RTCSdpType.Pranswer;
                case "rollback": return RTCSdpType.Rollback;
                default: throw new ArgumentException($"Unknown SDP type '{type}'");
            }
        }
    }
}
