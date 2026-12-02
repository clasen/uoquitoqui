import type { AudioSettings, IceServer, IceTransportPolicy } from "@uoquitoqui/protocol";

export type Config = {
  server: {
    port: number;
    development: boolean;
    maxPayloadBytes: number;
    /** A socket that sends nothing for this long is closed. Clients ping more often. */
    idleTimeoutSec: number;
  };
  room: { maxMembers: number };
  session: {
    /** How long a member whose socket dropped keeps its place before the others see it leave. */
    resumeGraceMs: number;
  };
  ice: {
    servers: IceServer[];
    /**
     * `relay` forces every call through the TURN servers, to test them or to hide member addresses.
     * Omitted means `all`.
     */
    transportPolicy?: IceTransportPolicy;
  };
  /** Sent to members on every join. Both settings lower the packet rate, which is what TURN relaying costs. */
  audio: AudioSettings;
};

export const config: Config = {
  server: {
    port: 3000,
    development: process.env.NODE_ENV !== "production",
    maxPayloadBytes: 64 * 1024,
    idleTimeoutSec: 30,
  },
  room: { maxMembers: 8 },
  session: { resumeGraceMs: 30_000 },
  ice: {
    // Add TURN entries here ({ urls, username, credential }) for strict NATs.
    servers: [{ urls: ["stun:stun.l.google.com:19302"] }],
  },
  audio: { dtx: false, ptime: 20 },
};
