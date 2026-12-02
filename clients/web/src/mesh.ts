import type { AudioSettings, IceServer, IceTransportPolicy, JoinedMessage, SignalData } from "@uoquitoqui/protocol";
import { config } from "./config";
import { applyAudioSettings } from "./sdp";

export type PeerStatus = "connecting" | "connected" | "reconnecting";

export type MeshOptions = {
  track: MediaStreamTrack;
  sinkId: string;
  send(to: string, data: SignalData): void;
  onStatus(peerId: string, status: PeerStatus): void;
  onStream(peerId: string, stream: MediaStream): void;
};

type Timer = ReturnType<typeof setTimeout>;

type Peer = {
  id: string;
  /** The polite side yields when both sides offer at once. */
  polite: boolean;
  generation: number;
  pc: RTCPeerConnection;
  makingOffer: boolean;
  ignoreOffer: boolean;
  settingRemoteAnswer: boolean;
  everConnected: boolean;
  disconnectTimer: Timer | null;
  retryTimer: Timer | null;
  audio: HTMLAudioElement;
};

function isConnected(pc: RTCPeerConnection): boolean {
  return pc.iceConnectionState === "connected" || pc.iceConnectionState === "completed";
}

/**
 * One RTCPeerConnection per room member. A peer is only torn down when the server says the
 * member left; every other failure is retried forever (ICE restart, then a new connection).
 */
export class Mesh {
  private readonly peers = new Map<string, Peer>();
  private readonly awaitingRejoin = new Map<string, Timer>();
  /** Gives every outgoing track the same stream id so receivers see one stream per peer. */
  private readonly outbound = new MediaStream();
  private track: MediaStreamTrack;
  private sinkId: string;
  private selfId = "";
  private epoch: string | null = null;
  private iceServers: IceServer[] = [];
  private iceTransportPolicy: IceTransportPolicy = "all";
  /** Set by the first `joined`, which arrives before any peer exists. */
  private audio!: AudioSettings;

  constructor(private readonly options: MeshOptions) {
    this.track = options.track;
    this.sinkId = options.sinkId;
  }

  handleJoined(message: JoinedMessage, socketChanged: boolean): void {
    const serverRestarted = this.epoch !== null && this.epoch !== message.epoch;
    const sessionExpired = this.epoch !== null && !serverRestarted && !message.resumed;
    this.epoch = message.epoch;
    this.selfId = message.peerId;
    this.iceServers = message.iceServers;
    this.iceTransportPolicy = message.iceTransportPolicy;
    this.audio = message.audio;
    const present = new Set(message.members.map((member) => member.peerId));

    for (const id of [...this.peers.keys()]) {
      if (sessionExpired) {
        // The others dropped their side when the server announced our exit.
        this.remove(id);
      } else if (!present.has(id)) {
        // After a restart the snapshot only lists whoever rejoined first: wait for the rest.
        if (serverRestarted) this.expectRejoin(id, message.resumeGraceMs);
        else this.remove(id);
      }
    }
    if (socketChanged) {
      for (const peer of this.peers.values()) {
        // Members still missing after a restart are resynced when they rejoin.
        if (present.has(peer.id)) this.resync(peer, true);
      }
    }
    for (const id of present) this.add(id);
  }

  add(peerId: string): void {
    const existing = this.peers.get(peerId);
    const waiting = this.awaitingRejoin.get(peerId);
    if (waiting) {
      clearTimeout(waiting);
      this.awaitingRejoin.delete(peerId);
      if (existing) this.resync(existing, true);
    }
    if (existing) return;

    const audio = new Audio();
    audio.autoplay = true;
    const peer: Peer = {
      id: peerId,
      polite: this.selfId < peerId,
      generation: 0,
      pc: null as unknown as RTCPeerConnection,
      makingOffer: false,
      ignoreOffer: false,
      settingRemoteAnswer: false,
      everConnected: false,
      disconnectTimer: null,
      retryTimer: null,
      audio,
    };
    this.peers.set(peerId, peer);
    this.applySink(audio);
    this.open(peer, 0);
  }

  remove(peerId: string): void {
    const waiting = this.awaitingRejoin.get(peerId);
    if (waiting) clearTimeout(waiting);
    this.awaitingRejoin.delete(peerId);
    const peer = this.peers.get(peerId);
    if (!peer) return;
    this.peers.delete(peerId);
    this.closeConnection(peer);
    peer.audio.srcObject = null;
  }

  /** The member's signaling socket came back: signals lost meanwhile must be redone. */
  memberReconnected(peerId: string): void {
    const peer = this.peers.get(peerId);
    if (peer) this.resync(peer, false);
  }

  async handleSignal(from: string, data: SignalData): Promise<void> {
    const peer = this.peers.get(from);
    if (!peer || data.generation < peer.generation) return;
    if (data.generation > peer.generation) this.open(peer, data.generation);
    const pc = peer.pc;

    try {
      if ("description" in data) {
        const description: RTCSessionDescriptionInit = { ...data.description };
        if (description.sdp) description.sdp = applyAudioSettings(description.sdp, this.audio);
        const readyForOffer =
          !peer.makingOffer && (pc.signalingState === "stable" || peer.settingRemoteAnswer);
        const collision = description.type === "offer" && !readyForOffer;
        peer.ignoreOffer = !peer.polite && collision;
        if (peer.ignoreOffer) return;

        peer.settingRemoteAnswer = description.type === "answer";
        await pc.setRemoteDescription(description);
        peer.settingRemoteAnswer = false;
        if (description.type === "offer") {
          await pc.setLocalDescription();
          this.sendDescription(peer, pc);
        }
      } else {
        try {
          await pc.addIceCandidate(data.candidate ?? undefined);
        } catch (error) {
          if (!peer.ignoreOffer) throw error;
        }
      }
    } catch (error) {
      // The retry timer replaces a connection that never settles.
      if (peer.pc === pc) console.error(`signal from ${from} failed`, error);
    }
  }

  setTrack(track: MediaStreamTrack): void {
    this.track = track;
    for (const peer of this.peers.values()) {
      for (const sender of peer.pc.getSenders()) {
        sender.replaceTrack(track).catch((error) => console.error("replaceTrack failed", error));
      }
    }
  }

  setSink(sinkId: string): void {
    this.sinkId = sinkId;
    for (const peer of this.peers.values()) this.applySink(peer.audio);
  }

  /** Retries playback that the browser blocked before the first user gesture. */
  resumeAudio(): void {
    for (const peer of this.peers.values()) {
      if (peer.audio.paused && peer.audio.srcObject) void peer.audio.play().catch(() => {});
    }
  }

  close(): void {
    for (const id of [...this.peers.keys()]) this.remove(id);
    for (const timer of this.awaitingRejoin.values()) clearTimeout(timer);
    this.awaitingRejoin.clear();
  }

  /** Replaces the peer's connection with a fresh one at the given generation. */
  private open(peer: Peer, generation: number): void {
    if (peer.pc) this.closeConnection(peer);
    peer.generation = generation;
    peer.makingOffer = false;
    peer.ignoreOffer = false;
    peer.settingRemoteAnswer = false;

    const pc = new RTCPeerConnection({
      iceServers: this.iceServers,
      iceTransportPolicy: this.iceTransportPolicy,
    });
    peer.pc = pc;
    pc.addTrack(this.track, this.outbound);

    pc.onnegotiationneeded = async () => {
      try {
        peer.makingOffer = true;
        await pc.setLocalDescription();
        this.sendDescription(peer, pc);
      } catch (error) {
        if (peer.pc === pc) console.error(`offer to ${peer.id} failed`, error);
      } finally {
        peer.makingOffer = false;
      }
    };
    pc.onicecandidate = ({ candidate }) => {
      this.options.send(peer.id, {
        generation: peer.generation,
        candidate: candidate ? candidate.toJSON() : null,
      });
    };
    pc.ontrack = ({ streams, track }) => {
      const stream = streams[0] ?? new MediaStream([track]);
      peer.audio.srcObject = stream;
      void peer.audio.play().catch(() => {});
      this.options.onStream(peer.id, stream);
    };
    pc.oniceconnectionstatechange = () => this.onIceState(peer, pc);

    this.options.onStatus(peer.id, peer.everConnected ? "reconnecting" : "connecting");
    this.armRetry(peer);
  }

  private onIceState(peer: Peer, pc: RTCPeerConnection): void {
    if (isConnected(pc)) {
      this.clearTimers(peer);
      peer.everConnected = true;
      this.options.onStatus(peer.id, "connected");
    } else if (pc.iceConnectionState === "disconnected") {
      this.options.onStatus(peer.id, "reconnecting");
      peer.disconnectTimer ??= setTimeout(() => {
        peer.disconnectTimer = null;
        this.restartIce(peer);
      }, config.ice.disconnectedGraceMs);
    } else if (pc.iceConnectionState === "failed") {
      this.options.onStatus(peer.id, "reconnecting");
      this.restartIce(peer);
    }
  }

  private restartIce(peer: Peer): void {
    if (peer.disconnectTimer) clearTimeout(peer.disconnectTimer);
    peer.disconnectTimer = null;
    peer.pc.restartIce();
    this.armRetry(peer);
  }

  /**
   * Brings a peer back in step after signals may have been lost. A healthy connection only
   * refreshes its routes when our own network may have changed; anything else starts over.
   */
  private resync(peer: Peer, localNetworkMayHaveChanged: boolean): void {
    const healthy = isConnected(peer.pc) && peer.pc.signalingState === "stable";
    if (!healthy) this.open(peer, peer.generation + 1);
    else if (localNetworkMayHaveChanged) peer.pc.restartIce();
  }

  private armRetry(peer: Peer): void {
    peer.retryTimer ??= setTimeout(() => {
      peer.retryTimer = null;
      this.open(peer, peer.generation + 1);
    }, config.ice.retryTimeoutMs);
  }

  private expectRejoin(peerId: string, graceMs: number): void {
    const waiting = this.awaitingRejoin.get(peerId);
    if (waiting) clearTimeout(waiting);
    this.awaitingRejoin.set(
      peerId,
      setTimeout(() => this.remove(peerId), graceMs),
    );
  }

  private sendDescription(peer: Peer, pc: RTCPeerConnection): void {
    if (peer.pc !== pc || !pc.localDescription) return;
    this.options.send(peer.id, {
      generation: peer.generation,
      description: pc.localDescription.toJSON(),
    });
  }

  private closeConnection(peer: Peer): void {
    this.clearTimers(peer);
    const pc = peer.pc;
    pc.onnegotiationneeded = pc.onicecandidate = pc.ontrack = pc.oniceconnectionstatechange = null;
    pc.close();
  }

  private clearTimers(peer: Peer): void {
    if (peer.disconnectTimer) clearTimeout(peer.disconnectTimer);
    if (peer.retryTimer) clearTimeout(peer.retryTimer);
    peer.disconnectTimer = null;
    peer.retryTimer = null;
  }

  private applySink(audio: HTMLAudioElement): void {
    if (!("setSinkId" in audio)) return;
    audio.setSinkId(this.sinkId).catch((error) => console.error("setSinkId failed", error));
  }
}
