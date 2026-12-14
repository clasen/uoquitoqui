import { createHash, randomUUID } from "node:crypto";
import {
  AUDIO_PTIMES,
  limits,
  type ClientMessage,
  type ErrorCode,
  type JoinMessage,
  type Member,
  type ServerMessage,
} from "@uoquitoqui/protocol";
import type { Config } from "./config";

export interface Connection {
  send(message: ServerMessage): void;
  close(): void;
}

type Session = {
  peerId: string;
  nickname: string;
  roomId: string;
  connection: Connection | null;
  graceTimer: ReturnType<typeof setTimeout> | null;
};

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === "object" && value !== null;
}

function parseClientMessage(raw: string): ClientMessage | null {
  let value: unknown;
  try {
    value = JSON.parse(raw);
  } catch {
    return null;
  }
  if (!isRecord(value)) return null;

  switch (value.type) {
    case "ping":
    case "leave":
      return { type: value.type };
    case "join": {
      const { room, nickname, token } = value;
      if (typeof room !== "string" || !limits.roomIdPattern.test(room)) return null;
      if (typeof nickname !== "string") return null;
      const trimmed = nickname.trim();
      if (trimmed.length === 0 || trimmed.length > limits.nicknameMaxLength) return null;
      if (typeof token !== "string" || token.length < limits.tokenMinLength) return null;
      return { type: "join", room, nickname: trimmed, token };
    }
    case "signal": {
      const { to, data } = value;
      if (typeof to !== "string" || !isRecord(data)) return null;
      if (typeof data.generation !== "number") return null;
      const hasDescription = isRecord(data.description);
      const hasCandidate = "candidate" in data && (data.candidate === null || isRecord(data.candidate));
      if (hasDescription === hasCandidate) return null;
      return value as ClientMessage;
    }
    default:
      return null;
  }
}

/** Room membership, session resume and signal relay. Holds no transport of its own. */
export class Hub {
  readonly epoch = randomUUID();
  private readonly rooms = new Map<string, Map<string, Session>>();
  private readonly sessions = new Map<string, Session>();
  private readonly byConnection = new Map<Connection, Session>();

  constructor(private readonly config: Pick<Config, "room" | "session" | "ice" | "audio">) {
    const { dtx, ptime } = config.audio;
    if (typeof dtx !== "boolean") throw new Error(`config: audio.dtx must be a boolean, got ${String(dtx)}`);
    if (!AUDIO_PTIMES.includes(ptime)) {
      throw new Error(`config: audio.ptime must be one of ${AUDIO_PTIMES.join(", ")}, got ${String(ptime)}`);
    }
  }

  receive(connection: Connection, raw: string): void {
    const message = parseClientMessage(raw);
    if (message === null) return this.fail(connection, "invalid_message");

    switch (message.type) {
      case "ping":
        return connection.send({ type: "pong" });
      case "join":
        return this.join(connection, message);
      case "leave": {
        const session = this.byConnection.get(connection);
        if (session) this.remove(session);
        return;
      }
      case "signal": {
        const session = this.byConnection.get(connection);
        if (!session) return this.fail(connection, "not_joined");
        const target = this.sessions.get(message.to);
        if (!target || target.roomId !== session.roomId || target === session) {
          return this.fail(connection, "peer_not_found");
        }
        // A suspended target cannot receive; the sender renegotiates once it reconnects.
        target.connection?.send({ type: "signal", from: session.peerId, data: message.data });
        return;
      }
    }
  }

  /** The socket dropped without a `leave`: hold the session for the grace period. */
  disconnect(connection: Connection): void {
    const session = this.byConnection.get(connection);
    if (!session) return;
    this.byConnection.delete(connection);
    session.connection = null;
    session.graceTimer = setTimeout(() => this.remove(session), this.config.session.resumeGraceMs);
    this.broadcast(session, { type: "member.updated", member: this.toMember(session) });
  }

  close(): void {
    for (const session of this.sessions.values()) {
      if (session.graceTimer) clearTimeout(session.graceTimer);
    }
    this.byConnection.clear();
    this.sessions.clear();
    this.rooms.clear();
  }

  private join(connection: Connection, message: JoinMessage): void {
    const peerId = createHash("sha256").update(message.token).digest("hex").slice(0, 16);

    const bound = this.byConnection.get(connection);
    if (bound && bound.peerId !== peerId) this.remove(bound);

    let session = this.sessions.get(peerId);
    if (session && session.roomId !== message.room) {
      this.remove(session);
      session = undefined;
    }

    if (session) {
      const previous = session.connection;
      if (previous && previous !== connection) {
        this.byConnection.delete(previous);
        previous.close();
      }
      if (session.graceTimer) clearTimeout(session.graceTimer);
      session.graceTimer = null;
      session.connection = connection;
      session.nickname = message.nickname;
      this.byConnection.set(connection, session);
      this.sendJoined(session, true);
      this.broadcast(session, { type: "member.updated", member: this.toMember(session) });
      return;
    }

    const room = this.rooms.get(message.room) ?? new Map<string, Session>();
    if (room.size >= this.config.room.maxMembers) return this.fail(connection, "room_full");

    session = { peerId, nickname: message.nickname, roomId: message.room, connection, graceTimer: null };
    room.set(peerId, session);
    this.rooms.set(message.room, room);
    this.sessions.set(peerId, session);
    this.byConnection.set(connection, session);
    this.sendJoined(session, false);
    this.broadcast(session, { type: "member.joined", member: this.toMember(session) });
  }

  private remove(session: Session): void {
    if (session.graceTimer) clearTimeout(session.graceTimer);
    if (session.connection) this.byConnection.delete(session.connection);
    this.sessions.delete(session.peerId);
    const room = this.rooms.get(session.roomId);
    if (!room) throw new Error(`session ${session.peerId} points to missing room ${session.roomId}`);
    room.delete(session.peerId);
    if (room.size === 0) this.rooms.delete(session.roomId);
    this.broadcast(session, { type: "member.left", peerId: session.peerId });
  }

  private sendJoined(session: Session, resumed: boolean): void {
    const members = [...(this.rooms.get(session.roomId)?.values() ?? [])]
      .filter((other) => other !== session)
      .map((other) => this.toMember(other));
    session.connection?.send({
      type: "joined",
      peerId: session.peerId,
      epoch: this.epoch,
      resumed,
      resumeGraceMs: this.config.session.resumeGraceMs,
      iceServers: this.config.ice.servers,
      iceTransportPolicy: this.config.ice.transportPolicy ?? "all",
      audio: this.config.audio,
      members,
    });
  }

  private broadcast(from: Session, message: ServerMessage): void {
    for (const other of this.rooms.get(from.roomId)?.values() ?? []) {
      if (other !== from) other.connection?.send(message);
    }
  }

  private toMember(session: Session): Member {
    return { peerId: session.peerId, nickname: session.nickname, connected: session.connection !== null };
  }

  private fail(connection: Connection, code: ErrorCode): void {
    connection.send({ type: "error", code });
  }
}
