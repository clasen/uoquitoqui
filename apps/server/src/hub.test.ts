import { afterEach, expect, test } from "bun:test";
import type { ClientMessage, ServerMessage } from "@uoquitoqui/protocol";
import type { Config } from "./config";
import { Hub, type Connection } from "./hub";

const GRACE_MS = 40;
const hubs: Hub[] = [];

function createHub(maxMembers = 8, audio: Config["audio"] = { dtx: false, ptime: 20 }) {
  const hub = new Hub({
    room: { maxMembers },
    session: { resumeGraceMs: GRACE_MS },
    ice: { servers: [] },
    audio,
  });
  hubs.push(hub);
  return hub;
}

afterEach(() => {
  for (const hub of hubs.splice(0)) hub.close();
});

class FakeConnection implements Connection {
  received: ServerMessage[] = [];
  closed = false;
  send(message: ServerMessage) {
    this.received.push(message);
  }
  close() {
    this.closed = true;
  }
  last<T extends ServerMessage["type"]>(type: T) {
    const found = this.received.findLast((message) => message.type === type);
    if (!found) throw new Error(`no ${type} message received`);
    return found as Extract<ServerMessage, { type: T }>;
  }
  count(type: ServerMessage["type"]) {
    return this.received.filter((message) => message.type === type).length;
  }
}

function send(hub: Hub, connection: Connection, message: ClientMessage) {
  hub.receive(connection, JSON.stringify(message));
}

function join(hub: Hub, room: string, name: string, connection = new FakeConnection()) {
  send(hub, connection, { type: "join", room, nickname: name, token: `token-for-${name}-0123456789` });
  return connection;
}

const offer = { generation: 0, description: { type: "offer" as const, sdp: "x" } };

test("the first join creates the room and later joins see its members", () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");

  expect(ana.last("joined").members).toEqual([]);
  expect(beto.last("joined").members.map((member) => member.nickname)).toEqual(["ana"]);
  expect(ana.last("member.joined").member.peerId).toBe(beto.last("joined").peerId);
});

test("joining again with the same token resumes instead of adding a member", () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");
  join(hub, "sala", "beto", beto);

  expect(beto.last("joined").resumed).toBe(true);
  expect(ana.count("member.joined")).toBe(1);
  expect(beto.last("joined").members).toHaveLength(1);
});

test("signals are relayed only between members of the same room", () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");
  const carla = join(hub, "otra", "carla");

  send(hub, ana, { type: "signal", to: beto.last("joined").peerId, data: offer });
  expect(beto.last("signal")).toEqual({ type: "signal", from: ana.last("joined").peerId, data: offer });

  send(hub, ana, { type: "signal", to: carla.last("joined").peerId, data: offer });
  expect(ana.last("error").code).toBe("peer_not_found");
  expect(carla.count("signal")).toBe(0);
});

test("a dropped socket that rejoins within the grace period keeps its place", async () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");
  const betoId = beto.last("joined").peerId;

  hub.disconnect(beto);
  expect(ana.last("member.updated").member).toMatchObject({ peerId: betoId, connected: false });

  const betoAgain = join(hub, "sala", "beto");
  await Bun.sleep(GRACE_MS * 2);

  expect(betoAgain.last("joined")).toMatchObject({ peerId: betoId, resumed: true });
  expect(ana.last("member.updated").member.connected).toBe(true);
  expect(ana.count("member.left")).toBe(0);
});

test("a dropped socket that never returns leaves once the grace period ends", async () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");

  hub.disconnect(beto);
  await Bun.sleep(GRACE_MS * 2);

  expect(ana.last("member.left").peerId).toBe(beto.last("joined").peerId);
  expect(join(hub, "sala", "carla").last("joined").members).toHaveLength(1);
});

test("an explicit leave is announced immediately", () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");

  send(hub, beto, { type: "leave" });

  expect(ana.last("member.left").peerId).toBe(beto.last("joined").peerId);
});

test("socket closures after shutdown do not suspend members or start recovery", () => {
  const hub = createHub();
  const ana = join(hub, "sala", "ana");
  const beto = join(hub, "sala", "beto");

  hub.close();
  hub.disconnect(beto);
  expect(ana.count("member.updated")).toBe(0);
});

test("a full room rejects further members", () => {
  const hub = createHub(1);
  join(hub, "sala", "ana");

  expect(join(hub, "sala", "beto").last("error").code).toBe("room_full");
});

test("malformed messages are rejected", () => {
  const hub = createHub();
  const connection = new FakeConnection();

  hub.receive(connection, "not json");
  hub.receive(connection, JSON.stringify({ type: "join", room: "has spaces", nickname: "a", token: "x".repeat(20) }));

  expect(connection.count("error")).toBe(2);
});

test("audio settings changed while running reach the members that join afterwards", () => {
  const audio: Config["audio"] = { dtx: false, ptime: 20 };
  const hub = createHub(8, audio);

  expect(join(hub, "sala", "ana").last("joined").audio).toEqual({ dtx: false, ptime: 20 });

  audio.dtx = true;
  audio.ptime = 40;

  expect(join(hub, "sala", "beto").last("joined").audio).toEqual({ dtx: true, ptime: 40 });
});

test("a packet time that Opus cannot send is rejected at startup", () => {
  expect(() => createHub(8, { dtx: false, ptime: 30 as never })).toThrow("audio.ptime");
});
