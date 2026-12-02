import { expect, test } from "bun:test";
import { SIGNALING_PATH, type ClientMessage, type ServerMessage } from "@uoquitoqui/protocol";
import type { Config } from "./config";
import { createServer } from "./server";
import { sourceWeb } from "./web-source";

function testConfig(port: number): Config {
  return {
    server: { port, development: false, maxPayloadBytes: 64 * 1024, idleTimeoutSec: 30 },
    room: { maxMembers: 8 },
    session: { resumeGraceMs: 1_000 },
    ice: { servers: [] },
    audio: { dtx: false, ptime: 20 },
  };
}

class Client {
  private socket!: WebSocket;
  private queue: ServerMessage[] = [];
  private waiters: Array<() => void> = [];

  constructor(private readonly name: string) {}

  async connect(port: number) {
    this.socket = new WebSocket(`ws://localhost:${port}${SIGNALING_PATH}`);
    this.socket.onmessage = (event) => {
      this.queue.push(JSON.parse(String(event.data)) as ServerMessage);
      for (const wake of this.waiters.splice(0)) wake();
    };
    await new Promise((resolve, reject) => {
      this.socket.onopen = resolve;
      this.socket.onerror = reject;
    });
    this.send({ type: "join", room: "sala", nickname: this.name, token: `token-for-${this.name}-0123456789` });
    return this.next("joined");
  }

  send(message: ClientMessage) {
    this.socket.send(JSON.stringify(message));
  }

  async next<T extends ServerMessage["type"]>(type: T) {
    for (;;) {
      const index = this.queue.findIndex((message) => message.type === type);
      if (index >= 0) return this.queue.splice(index, 1)[0] as Extract<ServerMessage, { type: T }>;
      await new Promise<void>((resolve) => this.waiters.push(resolve));
    }
  }

  closed() {
    return new Promise((resolve) => this.socket.addEventListener("close", resolve));
  }
}

test("clients restore the room with the same identities after a server restart", async () => {
  let server = await createServer(testConfig(0), sourceWeb);
  const port = server.port;

  const ana = new Client("ana");
  const beto = new Client("beto");
  const anaBefore = await ana.connect(port);
  const betoBefore = await beto.connect(port);

  const data = { generation: 0, description: { type: "offer" as const, sdp: "x" } };
  beto.send({ type: "signal", to: anaBefore.peerId, data });
  expect(await ana.next("signal")).toEqual({ type: "signal", from: betoBefore.peerId, data });

  const dropped = Promise.all([ana.closed(), beto.closed()]);
  await server.stop();
  await dropped;
  server = await createServer(testConfig(port), sourceWeb);

  const anaAfter = await ana.connect(port);
  const betoAfter = await beto.connect(port);

  expect(anaAfter.peerId).toBe(anaBefore.peerId);
  expect(betoAfter.peerId).toBe(betoBefore.peerId);
  expect(anaAfter.epoch).not.toBe(anaBefore.epoch);
  expect(anaAfter.resumed).toBe(false);
  expect(betoAfter.members.map((member) => member.peerId)).toEqual([anaBefore.peerId]);

  await server.stop();
});
