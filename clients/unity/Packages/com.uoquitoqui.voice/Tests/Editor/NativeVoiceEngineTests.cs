using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Uoquitoqui.Voice.Tests
{
    public sealed class NativeVoiceEngineTests
    {
        /// <summary>A bridge that records calls, replays queued event batches and throws on demand.</summary>
        private sealed class FakeBridge : INativeVoiceBridge
        {
            public readonly List<string> Calls = new List<string>();
            public readonly Queue<string> Batches = new Queue<string>();
            public string StartError;
            /// <summary>The call with this name throws.</summary>
            public string Throw;

            private void Record(string call)
            {
                Calls.Add(call);
                if (Throw != null && call.StartsWith(Throw, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("bridge broke");
                }
            }

            public string Start()
            {
                Record("start");
                return StartError;
            }

            public void Stop() => Record("stop");
            public void SetMuted(bool muted) => Record($"setMuted({muted})");
            public void CreatePeer(int peer, string iceServersJson, bool relayOnly) => Record($"createPeer({peer})");
            public void CreateOffer(int peer, int operation) => Record($"createOffer({peer},{operation})");
            public void CreateAnswer(int peer, int operation) => Record($"createAnswer({peer},{operation})");

            public void SetLocalDescription(int peer, int operation, string type, string sdp) =>
                Record($"setLocal({peer},{operation},{type})");

            public void SetRemoteDescription(int peer, int operation, string type, string sdp) =>
                Record($"setRemote({peer},{operation},{type})");

            public void AddIceCandidate(int peer, int operation, string candidate, string sdpMid, int sdpMLineIndex) =>
                Record($"addIceCandidate({peer},{operation})");

            public void RestartIce(int peer) => Record($"restartIce({peer})");
            public void RequestLevels(int peer) => Record($"requestLevels({peer})");
            public void ClosePeer(int peer) => Record($"closePeer({peer})");

            public string Poll()
            {
                Record("poll");
                return Batches.Count > 0 ? Batches.Dequeue() : null;
            }
        }

        private FakeBridge _bridge;
        private NativeVoiceEngine _engine;
        private List<string> _failures;
        private double _now;

        [SetUp]
        public void SetUp()
        {
            _bridge = new FakeBridge();
            _now = 0;
            _engine = new NativeVoiceEngine(_bridge, new VoiceSettings(), () => _now);
            _failures = new List<string>();
            _engine.Failed += _failures.Add;
        }

        private IPeerLink StartedPeer()
        {
            Assert.That(_engine.Start(), Is.Null);
            return _engine.CreatePeer(new IceServerDto[0], false);
        }

        private void Report(params NativeEvent[] events)
        {
            _bridge.Batches.Enqueue(JsonUtility.ToJson(new NativeEventBatch { events = events }));
            _engine.Drain();
        }

        [Test]
        public void StartReportsWhyTheBridgeCannotRun()
        {
            _bridge.StartError = "no library";

            Assert.That(_engine.Start(), Is.EqualTo("no library"));
        }

        [Test]
        public void StartContainsABridgeThatThrows()
        {
            _bridge.Throw = "start";

            Assert.That(_engine.Start(), Is.EqualTo("bridge broke"));
        }

        [Test]
        public void CreateOfferFinishesWithTheDescriptionTheBridgeReports()
        {
            var link = StartedPeer();

            var offer = link.CreateOffer();
            Assert.That(offer.IsDone, Is.False);
            Report(new NativeEvent
            {
                kind = NativeEventKind.Operation, peer = 1, operation = 1, ok = true,
                type = "offer", sdp = "v=0\r\n", state = "stable",
            });

            Assert.That(offer.IsDone, Is.True);
            Assert.That(offer.IsError, Is.False);
            Assert.That(offer.Description.Type, Is.EqualTo(SdpType.Offer));
            Assert.That(offer.Description.Sdp, Is.EqualTo("v=0\r\n"));
        }

        [Test]
        public void OperationResultCarriesTheSignalingState()
        {
            var link = StartedPeer();

            var setLocal = link.SetLocalDescription(new SessionDescription(SdpType.Offer, "sdp"));
            Report(new NativeEvent
            {
                kind = NativeEventKind.Operation, peer = 1, operation = 1, ok = true, state = "have-local-offer",
            });

            Assert.That(setLocal.IsError, Is.False);
            Assert.That(link.SignalingState, Is.EqualTo(LinkSignalingState.HaveLocalOffer));
        }

        [Test]
        public void FailedOperationReportsTheError()
        {
            var link = StartedPeer();

            var answer = link.CreateAnswer();
            Report(new NativeEvent
            {
                kind = NativeEventKind.Operation, peer = 1, operation = 1, ok = false,
                error = "wrong state", state = "stable",
            });

            Assert.That(answer.Error, Is.EqualTo("wrong state"));
            Assert.That(_failures, Is.Empty);
        }

        [Test]
        public void EventsReachTheLink()
        {
            var link = StartedPeer();
            var negotiations = 0;
            var candidates = new List<IceCandidate>();
            var states = new List<LinkIceState>();
            link.NegotiationNeeded += () => negotiations++;
            link.CandidateFound += candidates.Add;
            link.IceStateChanged += states.Add;

            Report(
                new NativeEvent { kind = NativeEventKind.Negotiation, peer = 1 },
                new NativeEvent
                {
                    kind = NativeEventKind.Candidate, peer = 1, candidate = "candidate:1", sdpMid = "0", sdpMLineIndex = 2,
                },
                new NativeEvent { kind = NativeEventKind.Ice, peer = 1, state = "connected" },
                new NativeEvent { kind = NativeEventKind.Levels, peer = 1, local = 0.5f, remote = 0.25f });

            Assert.That(negotiations, Is.EqualTo(1));
            Assert.That(candidates[0].Candidate, Is.EqualTo("candidate:1"));
            Assert.That(candidates[0].SdpMLineIndex, Is.EqualTo(2));
            Assert.That(states, Is.EqualTo(new[] { LinkIceState.Connected }));
            Assert.That(link.Level, Is.EqualTo(0.25f));
            Assert.That(_engine.LocalLevel, Is.EqualTo(0.5f));
        }

        [Test]
        public void MutedEngineReportsNoLocalLevel()
        {
            StartedPeer();
            Report(new NativeEvent { kind = NativeEventKind.Levels, peer = 1, local = 0.5f });

            _engine.Muted = true;

            Assert.That(_engine.LocalLevel, Is.EqualTo(0));
            Assert.That(_bridge.Calls, Does.Contain("setMuted(True)"));
        }

        [Test]
        public void EventsOfAClosedPeerAreIgnored()
        {
            var link = StartedPeer();
            var negotiations = 0;
            link.NegotiationNeeded += () => negotiations++;
            var offer = link.CreateOffer();

            link.Close();
            Report(
                new NativeEvent { kind = NativeEventKind.Negotiation, peer = 1 },
                new NativeEvent { kind = NativeEventKind.Operation, peer = 1, operation = 1, ok = true, state = "stable" });

            Assert.That(negotiations, Is.EqualTo(0));
            Assert.That(offer.IsError, Is.True);
            Assert.That(link.CreateOffer().IsError, Is.True);
            Assert.That(_bridge.Calls.FindAll(call => call == "closePeer(1)"), Has.Count.EqualTo(1));
        }

        [Test]
        public void LevelsAreRequestedAtTheConfiguredInterval()
        {
            StartedPeer();

            _engine.Drain();
            _engine.Drain();
            Assert.That(_bridge.Calls.FindAll(call => call == "requestLevels(1)"), Has.Count.EqualTo(1));

            _now += new VoiceSettings().levelPollInterval;
            _engine.Drain();
            Assert.That(_bridge.Calls.FindAll(call => call == "requestLevels(1)"), Has.Count.EqualTo(2));
        }

        [Test]
        public void BridgeErrorEventTurnsTheEngineOffOnce()
        {
            var link = StartedPeer();
            var offer = link.CreateOffer();

            Report(new NativeEvent { kind = NativeEventKind.Error, error = "The microphone stopped" });
            _engine.Drain();

            Assert.That(_failures, Is.EqualTo(new[] { "The microphone stopped" }));
            Assert.That(offer.IsError, Is.True);
            var callsAfterFailure = _bridge.Calls.Count;
            Assert.That(link.CreateAnswer().IsError, Is.True);
            link.RestartIce();
            _engine.Drain();
            Assert.That(_bridge.Calls, Has.Count.EqualTo(callsAfterFailure));
        }

        [Test]
        public void BridgeThatThrowsTurnsTheEngineOffInsteadOfThrowing()
        {
            var link = StartedPeer();
            _bridge.Throw = "createOffer";

            var offer = link.CreateOffer();
            _engine.Drain();

            Assert.That(offer.IsError, Is.True);
            Assert.That(_failures, Has.Count.EqualTo(1));
            Assert.That(_failures[0], Does.Contain("bridge broke"));
        }

        [Test]
        public void UnreadableEventsTurnTheEngineOffInsteadOfThrowing()
        {
            StartedPeer();

            Report(new NativeEvent { kind = NativeEventKind.Ice, peer = 1, state = "melted" });

            Assert.That(_failures, Has.Count.EqualTo(1));
        }

        [Test]
        public void DisposeStopsTheBridgeEvenWhenStopThrows()
        {
            StartedPeer();
            _bridge.Throw = "stop";
            LogAssert.Expect(LogType.Warning, new Regex("Voice engine stop failed"));

            _engine.Dispose();
            _engine.Dispose();

            Assert.That(_bridge.Calls.FindAll(call => call == "stop"), Has.Count.EqualTo(1));
        }
    }
}
