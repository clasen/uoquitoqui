import type { Config } from "./config";
import { createServer as createServerWith } from "./server";
import { createSite as createSiteWith, type Site } from "./site";
import { packagedWeb } from "./web-packaged";

export * from "@uoquitoqui/protocol";
export { config, type Config } from "./config";
export type { RequestHandler, Site, SiteHost } from "./site";

/** The whole server as one site, to mount in roster-server or in any node:http server. */
export function createSite(config: Config): Site {
  return createSiteWith(config, packagedWeb);
}

/** Runs the site on its own HTTP listener at config.server.port. */
export function createServer(config: Config) {
  return createServerWith(config, packagedWeb);
}
