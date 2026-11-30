import { join } from "node:path";
import { requireIndex, WEB_INDEX, type Asset, type OpenWeb } from "./web";

export const WEB_ENTRY = join(import.meta.dir, "../../../clients/web/index.html");

async function buildWeb(minify: boolean): Promise<Map<string, Asset>> {
  const result = await Bun.build({ entrypoints: [WEB_ENTRY], minify });
  const assets = new Map<string, Asset>();
  for (const output of result.outputs) {
    assets.set(`/${output.path.replace(/^\.\//, "")}`, { type: output.type, body: new Uint8Array(await output.arrayBuffer()) });
  }
  return requireIndex(assets);
}

/** Builds the web client from the repository sources, in memory. */
export const sourceWeb: OpenWeb = (config) => {
  let web = buildWeb(!config.server.development);
  return async (pathname) => {
    // In development every page load picks up edits to the web client.
    if (config.server.development && pathname === WEB_INDEX) web = buildWeb(false);
    return (await web).get(pathname);
  };
};
