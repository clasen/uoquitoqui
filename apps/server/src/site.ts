import type { IncomingMessage, ServerResponse } from "node:http";
import type { Duplex } from "node:stream";
import { SIGNALING_PATH } from "@uoquitoqui/protocol";
import { WebSocketServer, type WebSocket } from "ws";
import type { Config } from "./config";
import { Hub } from "./hub";
import { WEB_INDEX, type OpenWeb } from "./web";

/**
 * The part of an HTTP server a site needs. A roster-server virtual server satisfies it, and
 * so does the adapter in server.ts.
 */
export type SiteHost = {
  on(event: "upgrade", listener: (request: IncomingMessage, socket: Duplex, head: Buffer) => void): unknown;
  onClose(hook: () => void | Promise<void>): unknown;
};

export type RequestHandler = (request: IncomingMessage, response: ServerResponse) => Promise<void>;

/** Same shape as roster-server's SiteFactory: must return synchronously. */
export type Site = (host: SiteHost) => RequestHandler;

function pathOf(request: IncomingMessage): string {
  return new URL(request.url ?? "/", "http://localhost").pathname;
}

/** The whole server as one site: the web client over HTTP and signaling over WebSocket. */
export function createSite(config: Config, openWeb: OpenWeb): Site {
  return (host) => {
    const hub = new Hub(config);
    const sockets = new WebSocketServer({ noServer: true, maxPayload: config.server.maxPayloadBytes });
    const idleTimers = new Map<WebSocket, ReturnType<typeof setTimeout>>();
    const web = openWeb(config);

    const watchIdle = (socket: WebSocket) => {
      clearTimeout(idleTimers.get(socket));
      idleTimers.set(
        socket,
        setTimeout(() => socket.terminate(), config.server.idleTimeoutSec * 1000),
      );
    };

    host.on("upgrade", (request, socket, head) => {
      if (pathOf(request) !== SIGNALING_PATH) {
        socket.destroy();
        return;
      }
      sockets.handleUpgrade(request, socket, head, (client) => {
        const connection = {
          send: (message: unknown) => client.send(JSON.stringify(message)),
          close: () => client.close(),
        };
        watchIdle(client);
        client.on("error", () => client.terminate());
        client.on("message", (raw) => {
          watchIdle(client);
          hub.receive(connection, raw.toString());
        });
        client.on("close", () => {
          clearTimeout(idleTimers.get(client));
          idleTimers.delete(client);
          hub.disconnect(connection);
        });
      });
    });

    host.onClose(() => {
      hub.close();
      for (const [client, timer] of idleTimers) {
        clearTimeout(timer);
        client.terminate();
      }
      sockets.close();
    });

    return async (request, response) => {
      if (request.method !== "GET" && request.method !== "HEAD") {
        response.writeHead(405, { Allow: "GET, HEAD" }).end();
        return;
      }
      const pathname = pathOf(request) === "/" ? WEB_INDEX : pathOf(request);
      const asset = await web(pathname);
      if (!asset) {
        response.writeHead(404).end("Not found");
        return;
      }
      response.writeHead(200, { "Content-Type": asset.type, "Content-Length": asset.body.byteLength });
      response.end(request.method === "HEAD" ? undefined : asset.body);
    };
  };
}
