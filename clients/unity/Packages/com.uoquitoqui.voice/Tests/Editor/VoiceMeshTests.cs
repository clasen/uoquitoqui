using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Uoquitoqui.Voice.Tests
{
    public sealed class VoiceMeshTests
    {
        private const string Self = "m";
        // The polite side is the one whose id sorts first.
        private const string PeerWeYieldTo = "z";
        private const string PeerThatYields = "a";

        private VoiceSettings _settings;
        private FakeVoiceEngine _engine;
        private List<object> _sent;
        private double _now;
        private VoiceMesh _mesh;

        [SetUp]
        public void SetUp()
        {
            _settings = new VoiceSettings();
            _engine = new FakeVoiceEngine();
            _sent = new List<object>();
            _now = 100;
            _mesh = new VoiceMesh(_settings, _engine, _sent.Add, () => _now);
        }

        private FakePeerLink Join(string peerId)
        {
            _mesh.HandleJoined(
                new ServerMessage
                {
                    peerId = Self,
                    epoch = "epoch",
                    iceServers = new IceServerDto[0],
                    audio = new AudioDto { ptime = 20 },
                    members = new[] { new MemberDto { peerId = peerId, connected = true } },
                },
                false);
            return _engine.Links.Single();
        }

        private void Receive(string from, string type, int generation = 0)
        {
            _mesh.HandleSignal(from, new IncomingSignalDto
            {
                generation = generation,
                description = new DescriptionDto { type = type, sdp = $"remote {type}" },
            });
        }

        private IEnumerable<string> SentDescriptions() =>
            _sent.OfType<DescriptionSignal>().Select(signal => signal.data.description.type);

        [Test]
        public void NegotiationSendsAnOfferAndAppliesTheAnswer()
        {
            var link = Join(PeerThatYields);

            link.RaiseNegotiationNeeded();
            Receive(PeerThatYields, "answer");

            Assert.That(link.Calls, Is.EqualTo(new[] { "createOffer", "setLocal(offer)", "setRemote(answer)" }));
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { "offer" }));
            Assert.That(link.SignalingState, Is.EqualTo(LinkSignalingState.Stable));
        }

        [Test]
        public void RemoteOfferIsAnswered()
        {
            var link = Join(PeerThatYields);

            Receive(PeerThatYields, "offer");

            Assert.That(link.Calls, Is.EqualTo(new[] { "setRemote(offer)", "createAnswer", "setLocal(answer)" }));
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { "answer" }));
        }

        [Test]
        public void PoliteSideRollsBackItsOfferWhenBothOffer()
        {
            var link = Join(PeerWeYieldTo);
            link.RaiseNegotiationNeeded();

            Receive(PeerWeYieldTo, "offer");

            Assert.That(link.Calls.Skip(2), Is.EqualTo(new[]
            {
                "setLocal(rollback)", "setRemote(offer)", "createAnswer", "setLocal(answer)",
            }));
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { "offer", "answer" }));
        }

        [Test]
        public void ImpoliteSideKeepsItsOfferWhenBothOffer()
        {
            var link = Join(PeerThatYields);
            link.RaiseNegotiationNeeded();

            Receive(PeerThatYields, "offer");

            Assert.That(link.Calls, Is.EqualTo(new[] { "createOffer", "setLocal(offer)" }));
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { "offer" }));
        }

        [Test]
        public void OperationsOfALinkRunOneAtATime()
        {
            var link = Join(PeerThatYields);
            link.Hold = true;

            Receive(PeerThatYields, "offer");
            _mesh.HandleSignal(PeerThatYields, new IncomingSignalDto
            {
                candidate = new CandidateDto { candidate = "candidate:1", sdpMid = "0" },
            });
            Assert.That(link.Calls, Is.EqualTo(new[] { "setRemote(offer)" }));

            link.Hold = false;
            link.Release();
            _mesh.Tick();

            Assert.That(link.Calls, Is.EqualTo(new[]
            {
                "setRemote(offer)", "createAnswer", "setLocal(answer)", "addIceCandidate(candidate:1)",
            }));
        }

        [Test]
        public void FailedOperationStopsThatNegotiationOnly()
        {
            var link = Join(PeerThatYields);
            link.FailNext = "createOffer";

            link.RaiseNegotiationNeeded();
            Assert.That(_sent, Is.Empty);

            link.RaiseNegotiationNeeded();
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { "offer" }));
        }

        [Test]
        public void CandidatesAreSentWithTheCurrentGeneration()
        {
            var link = Join(PeerThatYields);

            link.RaiseCandidateFound(new IceCandidate("candidate:1", "0", 0));

            var signal = _sent.OfType<CandidateSignal>().Single();
            Assert.That(signal.to, Is.EqualTo(PeerThatYields));
            Assert.That(signal.data.candidate.candidate, Is.EqualTo("candidate:1"));
            Assert.That(signal.data.generation, Is.EqualTo(0));
        }

        [TestCase("offer")]
        [TestCase("answer")]
        public void LocalDescriptionPrecedesCandidatesFromTheSameFrame(string type)
        {
            var link = Join(PeerThatYields);
            link.Hold = true;
            if (type == "offer") link.RaiseNegotiationNeeded();
            else
            {
                Receive(PeerThatYields, "offer");
                link.Release();
                _mesh.Tick();
            }
            link.Release();
            _mesh.Tick();

            link.RaiseCandidateFound(new IceCandidate("first", "0", 0));
            link.Release();
            link.RaiseCandidateFound(new IceCandidate("second", "0", 0));
            Assert.That(_sent, Is.Empty);
            _mesh.Tick();

            Assert.That(_sent.First(), Is.TypeOf<DescriptionSignal>());
            Assert.That(SentDescriptions(), Is.EqualTo(new[] { type }));
            Assert.That(_sent.OfType<CandidateSignal>().Select(signal => signal.data.candidate.candidate),
                Is.EqualTo(new[] { "first", "second" }));
        }

        [Test]
        public void FailedLocalDescriptionDiscardsItsCandidates()
        {
            var link = Join(PeerThatYields);
            link.Hold = true;
            link.RaiseNegotiationNeeded();
            link.FailNext = "setLocal";
            link.Release();
            _mesh.Tick();
            link.RaiseCandidateFound(new IceCandidate("stale", "0", 0));
            link.Release();
            _mesh.Tick();
            Assert.That(_sent, Is.Empty);

            link.Hold = false;
            link.RaiseNegotiationNeeded();
            link.RaiseCandidateFound(new IceCandidate("current", "0", 0));
            Assert.That(_sent.OfType<CandidateSignal>().Single().data.candidate.candidate, Is.EqualTo("current"));
        }

        [Test]
        public void ConnectedIceReportsThePeerAsConnected()
        {
            var link = Join(PeerThatYields);
            Assert.That(_mesh.GetStatus(PeerThatYields), Is.EqualTo(PeerStatus.Connecting));

            link.SetIceState(LinkIceState.Connected);

            Assert.That(_mesh.GetStatus(PeerThatYields), Is.EqualTo(PeerStatus.Connected));
        }

        [Test]
        public void FailedIceIsRestarted()
        {
            var link = Join(PeerThatYields);
            link.SetIceState(LinkIceState.Connected);

            link.SetIceState(LinkIceState.Failed);

            Assert.That(link.Calls, Does.Contain("restartIce"));
            Assert.That(_mesh.GetStatus(PeerThatYields), Is.EqualTo(PeerStatus.Reconnecting));
        }

        [Test]
        public void DisconnectedIceIsRestartedAfterTheGracePeriod()
        {
            var link = Join(PeerThatYields);
            link.SetIceState(LinkIceState.Connected);
            link.SetIceState(LinkIceState.Disconnected);

            _mesh.Tick();
            Assert.That(link.Calls, Does.Not.Contain("restartIce"));

            _now += _settings.iceDisconnectedGrace;
            _mesh.Tick();
            Assert.That(link.Calls, Does.Contain("restartIce"));
        }

        [Test]
        public void PeerThatNeverConnectsGetsANewConnection()
        {
            var first = Join(PeerThatYields);

            _now += _settings.iceRetryTimeout;
            _mesh.Tick();

            Assert.That(first.Closed, Is.True);
            Assert.That(_engine.Links, Has.Count.EqualTo(2));
            _engine.Links[1].RaiseCandidateFound(new IceCandidate("candidate:1", "0", 0));
            Assert.That(_sent.OfType<CandidateSignal>().Single().data.generation, Is.EqualTo(1));
        }

        [Test]
        public void SignalOfANewerGenerationReplacesTheConnection()
        {
            var first = Join(PeerThatYields);

            Receive(PeerThatYields, "offer", generation: 3);

            Assert.That(first.Closed, Is.True);
            Assert.That(first.Calls, Is.Empty);
            Assert.That(_engine.Links[1].Calls, Does.Contain("setRemote(offer)"));
        }

        [Test]
        public void ReplacedConnectionNoLongerSignals()
        {
            var first = Join(PeerThatYields);
            _now += _settings.iceRetryTimeout;
            _mesh.Tick();

            first.RaiseNegotiationNeeded();
            first.RaiseCandidateFound(new IceCandidate("candidate:1", "0", 0));
            first.SetIceState(LinkIceState.Connected);

            Assert.That(_sent, Is.Empty);
            Assert.That(_mesh.GetStatus(PeerThatYields), Is.EqualTo(PeerStatus.Connecting));
        }

        [Test]
        public void RemovedPeerClosesItsConnection()
        {
            var link = Join(PeerThatYields);

            _mesh.Remove(PeerThatYields);

            Assert.That(link.Closed, Is.True);
        }
    }
}
