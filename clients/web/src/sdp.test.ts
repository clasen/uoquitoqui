import { expect, test } from "bun:test";
import { applyAudioSettings } from "./sdp";

const AUDIO = [
  "m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9",
  "c=IN IP4 0.0.0.0",
  "a=mid:0",
  "a=sendrecv",
  "a=rtpmap:111 opus/48000/2",
  "a=rtcp-fb:111 transport-cc",
  "a=fmtp:111 minptime=10;useinbandfec=1",
  "a=rtpmap:63 red/48000/2",
  "a=fmtp:63 111/111",
  "a=rtpmap:9 G722/8000",
];

function sdp(audio: string[] = AUDIO, rest: string[] = []) {
  return ["v=0", "o=- 1 2 IN IP4 127.0.0.1", "s=-", "t=0 0", ...audio, ...rest, ""].join("\r\n");
}

function replaced(from: string, ...to: string[]) {
  return AUDIO.flatMap((line) => (line === from ? to : [line]));
}

const OPUS_FMTP = "a=fmtp:111 minptime=10;useinbandfec=1";

test("default settings leave the description untouched", () => {
  expect(applyAudioSettings(sdp(), { dtx: false, ptime: 20 })).toBe(sdp());
});

test("dtx is added to the Opus format parameters and to nothing else", () => {
  const expected = sdp(replaced(OPUS_FMTP, `${OPUS_FMTP};usedtx=1`));

  expect(applyAudioSettings(sdp(), { dtx: true, ptime: 20 })).toBe(expected);
});

test("applying dtx twice adds it once", () => {
  const once = applyAudioSettings(sdp(), { dtx: true, ptime: 20 });

  expect(applyAudioSettings(once, { dtx: true, ptime: 20 })).toBe(once);
});

test("dtx overrides a description that turns it off", () => {
  const off = sdp(replaced(OPUS_FMTP, "a=fmtp:111 usedtx=0;useinbandfec=1"));

  expect(applyAudioSettings(off, { dtx: true, ptime: 20 })).toBe(
    sdp(replaced(OPUS_FMTP, "a=fmtp:111 usedtx=1;useinbandfec=1")),
  );
});

test("dtx adds the format parameters line when Opus has none", () => {
  const bare = sdp(replaced(OPUS_FMTP));

  expect(applyAudioSettings(bare, { dtx: true, ptime: 20 })).toBe(
    sdp(replaced(OPUS_FMTP).flatMap((line) => (line.startsWith("a=rtpmap:111 ") ? [line, "a=fmtp:111 usedtx=1"] : [line]))),
  );
});

test("a packet time is added at the end of the audio section", () => {
  const video = ["m=video 9 UDP/TLS/RTP/SAVPF 96", "a=mid:1", "a=rtpmap:96 VP8/90000"];

  expect(applyAudioSettings(sdp(AUDIO, video), { dtx: false, ptime: 40 })).toBe(sdp([...AUDIO, "a=ptime:40"], video));
});

test("a packet time replaces the one in the description", () => {
  const withPtime = sdp(replaced("a=sendrecv", "a=sendrecv", "a=ptime:60"));

  expect(applyAudioSettings(withPtime, { dtx: false, ptime: 40 })).toBe(
    sdp(replaced("a=sendrecv", "a=sendrecv", "a=ptime:40")),
  );
});

test("both settings apply together and keep bare line feeds", () => {
  const unix = sdp().replaceAll("\r\n", "\n");
  const expected = sdp([...replaced(OPUS_FMTP, `${OPUS_FMTP};usedtx=1`), "a=ptime:40"]).replaceAll("\r\n", "\n");

  expect(applyAudioSettings(unix, { dtx: true, ptime: 40 })).toBe(expected);
});

test("a description without Opus gets no dtx", () => {
  const g722 = sdp(["m=audio 9 UDP/TLS/RTP/SAVPF 9", "a=mid:0", "a=rtpmap:9 G722/8000"]);

  expect(applyAudioSettings(g722, { dtx: true, ptime: 20 })).toBe(g722);
});

test("a description without audio is left untouched", () => {
  const dataOnly = sdp(["m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "a=mid:0", "a=sctp-port:5000"]);

  expect(applyAudioSettings(dataOnly, { dtx: true, ptime: 40 })).toBe(dataOnly);
});
