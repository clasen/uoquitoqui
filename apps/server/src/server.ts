import { createServer as createHttpServer } from "node:http";
import type { AddressInfo } from "node:net";
import type { Config } from "./config";
import { createSite } from "./site";
import type { OpenWeb } from "./web";

/** Runs the site on its own HTTP listener, for development and behind a reverse proxy. */
export async function createServer(config: Config, openWeb: OpenWeb) {
  const server = createHttpServer();
  const closeHooks: Array<() => void | Promise<void>> = [];

  const handle = createSite(config, openWeb)({
    on: (event, listener) => server.on(event, listener),
    onClose: (hook) => closeHooks.push(hook),
  });
  server.on("request", (request, response) => {
    handle(request, response).catch((error) => {
      console.error(error);
      response.writeHead(500).end();
    });
  });

  await new Promise<void>((resolve, reject) => {
    server.once("error", reject);
    server.listen(config.server.port, resolve);
  });

  return {
    port: (server.address() as AddressInfo).port,
    async stop() {
      await Promise.all(closeHooks.map((hook) => hook()));
      server.closeAllConnections();
      await new Promise<void>((resolve, reject) => {
        server.close((error) => (error ? reject(error) : resolve()));
      });
    },
  };
}
