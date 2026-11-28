import { SIGNALING_PATH } from "@uoquitoqui/protocol";
import type { Config } from "./config";
import { Hub, type Connection } from "./hub";

type SocketData = { connection: Connection | null };

export function createServer(config: Config, routes: Record<string, Bun.HTMLBundle> = {}) {
  const hub = new Hub(config);

  const server = Bun.serve({
    port: config.server.port,
    development: config.server.development,
    routes,
    fetch(request, server) {
      if (new URL(request.url).pathname !== SIGNALING_PATH) {
        return new Response("Not found", { status: 404 });
      }
      const data: SocketData = { connection: null };
      if (server.upgrade(request, { data })) return undefined;
      return new Response("Expected a WebSocket upgrade", { status: 426 });
    },
    websocket: {
      data: {} as SocketData,
      idleTimeout: config.server.idleTimeoutSec,
      maxPayloadLength: config.server.maxPayloadBytes,
      open(socket) {
        socket.data.connection = {
          send: (message) => void socket.send(JSON.stringify(message)),
          close: () => socket.close(),
        };
      },
      message(socket, raw) {
        const connection = socket.data.connection;
        if (!connection) throw new Error("message received before the socket opened");
        hub.receive(connection, typeof raw === "string" ? raw : raw.toString());
      },
      close(socket) {
        if (socket.data.connection) hub.disconnect(socket.data.connection);
      },
    },
  });

  return {
    port: server.port,
    async stop() {
      hub.close();
      await server.stop(true);
    },
  };
}
