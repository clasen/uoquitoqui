using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Uoquitoqui.Voice.Tests
{
    public sealed class SdpAudioTests
    {
        private const string OpusFmtp = "a=fmtp:111 minptime=10;useinbandfec=1";

        private static readonly string[] Audio =
        {
            "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9",
            "c=IN IP4 0.0.0.0",
            "a=mid:0",
            "a=sendrecv",
            "a=rtpmap:111 opus/48000/2",
            "a=rtcp-fb:111 transport-cc",
            OpusFmtp,
            "a=rtpmap:63 red/48000/2",
            "a=fmtp:63 111/111",
            "a=rtpmap:9 G722/8000",
        };

        private static string Sdp(IEnumerable<string> audio, params string[] rest)
        {
            var session = new[] { "v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0" };
            return string.Join("\r\n", session.Concat(audio).Concat(rest).Append(""));
        }

        private static string[] Replaced(string from, params string[] to)
        {
            return Audio.SelectMany(line => line == from ? to : new[] { line }).ToArray();
        }

        [Test]
        public void DefaultSettingsLeaveTheDescriptionUntouched()
        {
            Assert.AreEqual(Sdp(Audio), SdpAudio.Apply(Sdp(Audio), false, 20));
        }

        [Test]
        public void DtxIsAddedToTheOpusFormatParametersAndToNothingElse()
        {
            var expected = Sdp(Replaced(OpusFmtp, OpusFmtp + ";usedtx=1"));

            Assert.AreEqual(expected, SdpAudio.Apply(Sdp(Audio), true, 20));
        }

        [Test]
        public void ApplyingDtxTwiceAddsItOnce()
        {
            var once = SdpAudio.Apply(Sdp(Audio), true, 20);

            Assert.AreEqual(once, SdpAudio.Apply(once, true, 20));
        }

        [Test]
        public void DtxOverridesADescriptionThatTurnsItOff()
        {
            var off = Sdp(Replaced(OpusFmtp, "a=fmtp:111 usedtx=0;useinbandfec=1"));

            Assert.AreEqual(
                Sdp(Replaced(OpusFmtp, "a=fmtp:111 usedtx=1;useinbandfec=1")),
                SdpAudio.Apply(off, true, 20));
        }

        [Test]
        public void DtxAddsTheFormatParametersLineWhenOpusHasNone()
        {
            var bare = Replaced(OpusFmtp);
            var expected = bare.SelectMany(line =>
                line.StartsWith("a=rtpmap:111 ") ? new[] { line, "a=fmtp:111 usedtx=1" } : new[] { line });

            Assert.AreEqual(Sdp(expected), SdpAudio.Apply(Sdp(bare), true, 20));
        }

        [Test]
        public void APacketTimeIsAddedAtTheEndOfTheAudioSection()
        {
            var video = new[] { "m=video 9 UDP/TLS/RTP/SAVPF 96", "a=mid:1", "a=rtpmap:96 VP8/90000" };

            Assert.AreEqual(
                Sdp(Audio.Append("a=ptime:40"), video),
                SdpAudio.Apply(Sdp(Audio, video), false, 40));
        }

        [Test]
        public void APacketTimeReplacesTheOneInTheDescription()
        {
            var withPtime = Sdp(Replaced("a=sendrecv", "a=sendrecv", "a=ptime:60"));

            Assert.AreEqual(
                Sdp(Replaced("a=sendrecv", "a=sendrecv", "a=ptime:40")),
                SdpAudio.Apply(withPtime, false, 40));
        }

        [Test]
        public void BothSettingsApplyTogetherAndKeepBareLineFeeds()
        {
            var unix = Sdp(Audio).Replace("\r\n", "\n");
            var expected = Sdp(Replaced(OpusFmtp, OpusFmtp + ";usedtx=1").Append("a=ptime:40")).Replace("\r\n", "\n");

            Assert.AreEqual(expected, SdpAudio.Apply(unix, true, 40));
        }

        [Test]
        public void ADescriptionWithoutOpusGetsNoDtx()
        {
            var g722 = Sdp(new[] { "m=audio 9 UDP/TLS/RTP/SAVPF 9", "a=mid:0", "a=rtpmap:9 G722/8000" });

            Assert.AreEqual(g722, SdpAudio.Apply(g722, true, 20));
        }

        [Test]
        public void ADescriptionWithoutAudioIsLeftUntouched()
        {
            var dataOnly = Sdp(new[] { "m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:0", "a=sctp-port:5000" });

            Assert.AreEqual(dataOnly, SdpAudio.Apply(dataOnly, true, 40));
        }

        [Test]
        public void ADescriptionWithoutSdpIsLeftUntouched()
        {
            Assert.IsNull(SdpAudio.Apply(null, true, 40));
        }
    }
}
