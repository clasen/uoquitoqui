import {
  SIGNALING_PATH,
  type ClientMessage,
  type JoinedMessage,
  type ServerMessage,
  type SignalData,
} from "@uoquitoqui/protocol";
import { config } from "./config";

export type SignalingStatus = "connecting" | "open" | "reconnecting";

export type SignalingHandlers = {
  /** `socketChanged` is true for the first `joined` received on a new socket. */
  onJoined(message: JoinedMessage, socketChanged: boolean): void;
  onMessage(message: Exclude<ServerMessage, JoinedMessage | { type: "pong" }>): void;
  onStatus(status: SignalingStatus): void;
};

type Identity = { room: string; nickname: string; token: string };

/**
 * WebSocket to the signaling server that never gives up. Every (re)connection sends the
 * same idempotent `join`, so resuming a session and rebuilding a room after a server
 * restart are the same code path.
 */
export class Signaling {
  private socket: WebSocket | null = null;
  private joined = false;
  private everJoined = false;
  private attempt = 0;
  private lastPongAt = 0;
  private retryTimer: ReturnType<typeof setTimeout> | null = null;
  private pingTimer: ReturnType<typeof setInterval> | null = null;

  constructor(
    private readonly identity: Identity,
    private readonly handlers: SignalingHandlers,
  ) {}

  start(): void {
    window.addEventListener("online", this.onOnline);
    document.addEventListener("visibilitychange", this.onVisibility);
    this.connect();
  }

  /** Leaves the room for good. */
  stop(): void {
    window.removeEventListener("online", this.onOnline);
    document.removeEventListener("visibilitychange", this.onVisibility);
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this.retryTimer = null;
    if (this.joined) this.write({ type: "leave" });
    this.dropSocket();
  }

  setNickname(nickname: string): void {
    this.identity.nickname = nickname;
    if (this.joined) this.write({ type: "join", ...this.identity });
  }

  /** Signals sent while the socket is down are dropped; the mesh resyncs on reconnect. */
  signal(to: string, data: SignalData): void {
    if (this.joined) this.write({ type: "signal", to, data });
  }

  private connect(): void {
    this.handlers.onStatus(this.everJoined ? "reconnecting" : "connecting");
    const scheme = location.protocol === "https:" ? "wss" : "ws";
    const socket = new WebSocket(`${scheme}://${location.host}${SIGNALING_PATH}`);
    this.socket = socket;
    let socketChanged = true;

    socket.onopen = () => {
      this.lastPongAt = Date.now();
      this.write({ type: "join", ...this.identity });
      this.pingTimer = setInterval(() => this.heartbeat(), config.signaling.pingIntervalMs);
    };
    socket.onmessage = (event) => {
      const message = JSON.parse(String(event.data)) as ServerMessage;
      if (message.type === "pong") {
        this.lastPongAt = Date.now();
      } else if (message.type === "joined") {
        this.joined = true;
        this.everJoined = true;
        this.attempt = 0;
        this.handlers.onStatus("open");
        this.handlers.onJoined(message, socketChanged);
        socketChanged = false;
      } else {
        this.handlers.onMessage(message);
      }
    };
    socket.onclose = () => {
      this.dropSocket();
      this.scheduleRetry();
    };
  }

  private heartbeat(): void {
    if (Date.now() - this.lastPongAt > config.signaling.pongTimeoutMs) this.reconnectNow();
    else this.write({ type: "ping" });
  }

  private scheduleRetry(): void {
    this.handlers.onStatus(this.everJoined ? "reconnecting" : "connecting");
    const { reconnectBaseDelayMs, reconnectMaxDelayMs } = config.signaling;
    const ceiling = Math.min(reconnectMaxDelayMs, reconnectBaseDelayMs * 2 ** this.attempt);
    this.attempt += 1;
    this.retryTimer = setTimeout(() => {
      this.retryTimer = null;
      this.connect();
    }, ceiling * (0.5 + Math.random() / 2));
  }

  private reconnectNow(): void {
    if (this.retryTimer) clearTimeout(this.retryTimer);
    this.retryTimer = null;
    this.dropSocket();
    this.connect();
  }

  private dropSocket(): void {
    if (this.pingTimer) clearInterval(this.pingTimer);
    this.pingTimer = null;
    this.joined = false;
    const socket = this.socket;
    if (!socket) return;
    this.socket = null;
    socket.onopen = socket.onmessage = socket.onclose = null;
    socket.close();
  }

  private write(message: ClientMessage): void {
    if (this.socket?.readyState === WebSocket.OPEN) this.socket.send(JSON.stringify(message));
  }

  // A network change leaves the old socket bound to a dead route: replace it right away.
  private readonly onOnline = () => this.reconnectNow();

  private readonly onVisibility = () => {
    if (document.visibilityState === "visible" && this.socket === null) this.reconnectNow();
  };
}
