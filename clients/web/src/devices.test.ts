import { afterEach, expect, test } from "bun:test";
import { Devices } from "./devices";

const cleanup: Array<() => void> = [];

function stub(target: object, key: string, value: unknown) {
  const original = Object.getOwnPropertyDescriptor(target, key);
  Object.defineProperty(target, key, { configurable: true, value });
  cleanup.push(() => {
    if (original) Object.defineProperty(target, key, original);
    else Reflect.deleteProperty(target, key);
  });
}

afterEach(() => {
  for (const restore of cleanup.splice(0)) restore();
});

function microphone() {
  const track = { enabled: true, stopped: false, stop() { this.stopped = true; } };
  const stream = { getTracks: () => [track], getAudioTracks: () => [track] };
  return { stream, track };
}

function setup() {
  const requests: Array<(stream: ReturnType<typeof microphone>["stream"]) => void> = [];
  const media = Object.assign(new EventTarget(), {
    getUserMedia: () => new Promise((resolve) => requests.push(resolve)),
  });
  stub(navigator, "mediaDevices", media);
  stub(globalThis, "HTMLMediaElement", class {});
  stub(globalThis, "localStorage", { getItem: () => null, setItem() {} });
  const sent: object[] = [];
  const devices = new Devices((track) => sent.push(track), () => {});
  return { devices, requests, sent };
}

test("leaving stops a microphone that finishes opening after the room closes", async () => {
  const { devices, requests, sent } = setup();
  const mic = microphone();
  const switching = devices.selectInput("late");
  devices.close();
  requests[0]!(mic.stream);
  await switching;
  expect(mic.track.stopped).toBe(true);
  expect(sent).toBeEmpty();
});

test("a late microphone cannot replace the newest selection", async () => {
  const { devices, requests, sent } = setup();
  const first = microphone();
  const last = microphone();
  const a = devices.selectInput("first");
  const b = devices.selectInput("last");
  devices.setMuted(true);
  requests[1]!(last.stream);
  await b;
  requests[0]!(first.stream);
  await a;
  expect(first.track.stopped).toBe(true);
  expect(last.track.stopped).toBe(false);
  expect(last.track.enabled).toBe(false);
  expect(sent).toHaveLength(1);
  expect(sent[0]).toBe(last.track);
  devices.close();
});
