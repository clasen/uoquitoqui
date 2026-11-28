export const config = {
  signaling: {
    reconnectBaseDelayMs: 500,
    reconnectMaxDelayMs: 10_000,
    pingIntervalMs: 5_000,
    /** No pong for this long means the socket is dead even if it still looks open. */
    pongTimeoutMs: 12_000,
  },
  ice: {
    /** How long a "disconnected" peer may recover on its own before an ICE restart. */
    disconnectedGraceMs: 3_000,
    /** A peer that is not connected after this long gets a brand new connection. */
    retryTimeoutMs: 10_000,
  },
  voice: {
    speakingThreshold: 0.02,
    levelIntervalMs: 100,
  },
} as const;
