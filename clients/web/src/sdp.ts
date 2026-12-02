import type { AudioSettings } from "@uoquitoqui/protocol";

/** What a sender uses when the description it receives does not ask for anything else. */
const DEFAULT_PTIME = 20;

const OPUS_RTPMAP = /^a=rtpmap:(\d+) opus\//i;
const USEDTX = /(^|;)\s*usedtx=[^;]*/;

function enableDtx(section: string[]): void {
  const payloadTypes = section.flatMap((line) => OPUS_RTPMAP.exec(line)?.[1] ?? []);
  for (const payloadType of payloadTypes) {
    const prefix = `a=fmtp:${payloadType} `;
    const index = section.findIndex((line) => line.startsWith(prefix));
    if (index < 0) {
      const rtpmap = section.findIndex((line) => line.startsWith(`a=rtpmap:${payloadType} `));
      section.splice(rtpmap + 1, 0, `${prefix}usedtx=1`);
      continue;
    }
    const parameters = section[index]!.slice(prefix.length);
    section[index] =
      prefix + (USEDTX.test(parameters) ? parameters.replace(USEDTX, "$1usedtx=1") : `${parameters};usedtx=1`);
  }
}

function setPtime(section: string[], ptime: number): void {
  const line = `a=ptime:${ptime}`;
  const index = section.findIndex((existing) => existing.startsWith("a=ptime:"));
  if (index < 0) section.push(line);
  else section[index] = line;
}

/**
 * Rewrites the audio sections of a remote description so that this side encodes with the given
 * settings: a remote description states what the other side wants to receive. Default settings
 * return the description unchanged, and so does a description without audio or without Opus.
 */
export function applyAudioSettings(sdp: string, audio: AudioSettings): string {
  if (!audio.dtx && audio.ptime === DEFAULT_PTIME) return sdp;

  const newline = sdp.includes("\r\n") ? "\r\n" : "\n";
  const lines = sdp.split(newline);
  const trailing: string[] = [];
  while (lines.at(-1) === "") trailing.push(lines.pop()!);

  const sections: string[][] = [[]];
  for (const line of lines) {
    if (line.startsWith("m=")) sections.push([]);
    sections.at(-1)!.push(line);
  }
  for (const section of sections) {
    if (!section[0]?.startsWith("m=audio ")) continue;
    if (audio.dtx) enableDtx(section);
    if (audio.ptime !== DEFAULT_PTIME) setPtime(section, audio.ptime);
  }
  return [...sections.flat(), ...trailing].join(newline);
}
