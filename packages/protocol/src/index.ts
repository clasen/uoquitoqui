export const SIGNALING_PATH = "/ws";

export const limits = {
  roomIdPattern: /^[A-Za-z0-9_-]{1,64}$/,
  nicknameMaxLength: 32,
  tokenMinLength: 16,
} as const;

export type Member = {
  peerId: string;
  nickname: string;
  /** False while the member's signaling socket is down and its session is held for resume. */
  connected: boolean;
};

export type IceServer = {
  urls: string[];
  username?: string;
  credential?: string;
};

/** `relay` makes clients send audio only through TURN servers. */
export type IceTransportPolicy = "all" | "relay";

/** Opus frame lengths, in milliseconds, that a server may ask members to send. */
export const AUDIO_PTIMES = [10, 20, 40, 60] as const;

export type AudioPtime = (typeof AUDIO_PTIMES)[number];

/** How members encode the audio they send. Applies to connections negotiated afterwards. */
export type AudioSettings = {
  /** Opus discontinuous transmission: almost no packets while the member is silent. */
  dtx: boolean;
  /** Milliseconds of audio per packet. */
  ptime: AudioPtime;
};

export type SessionDescription = {
  type: "offer" | "answer" | "pranswer" | "rollback";
  sdp?: string;
};

export type IceCandidate = {
  candidate?: string;
  sdpMid?: string | null;
  sdpMLineIndex?: number | null;
  usernameFragment?: string | null;
};

/**
 * `generation` identifies which RTCPeerConnection of a pair the payload belongs to.
 * A side that receives a higher generation replaces its connection; lower ones are stale.
 */
export type SignalData = { generation: number } & (
  | { description: SessionDescription }
  | { candidate: IceCandidate | null }
);

export type JoinMessage = {
  type: "join";
  room: string;
  nickname: string;
  /** Client secret. The server derives the stable peerId from it. */
  token: string;
};

export type ClientMessage =
  | JoinMessage
  | { type: "leave" }
  | { type: "signal"; to: string; data: SignalData }
  | { type: "ping" };

export type ErrorCode = "invalid_message" | "room_full" | "not_joined" | "peer_not_found";

export type JoinedMessage = {
  type: "joined";
  peerId: string;
  /** Changes every time the server process starts. */
  epoch: string;
  /** True when the server still held this session. */
  resumed: boolean;
  resumeGraceMs: number;
  iceServers: IceServer[];
  iceTransportPolicy: IceTransportPolicy;
  audio: AudioSettings;
  /** Every other member of the room. */
  members: Member[];
};

export type ServerMessage =
  | JoinedMessage
  | { type: "member.joined"; member: Member }
  | { type: "member.updated"; member: Member }
  | { type: "member.left"; peerId: string }
  | { type: "signal"; from: string; data: SignalData }
  | { type: "pong" }
  | { type: "error"; code: ErrorCode };
