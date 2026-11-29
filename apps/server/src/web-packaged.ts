import { readdir } from "node:fs/promises";
import { join } from "node:path";
import { requireIndex, type Asset, type OpenWeb } from "./web";

/** Folder name of the prebuilt web client, next to the bundled server in the npm package. */
export const PACKAGED_WEB_DIR = "web";

async function readWeb(): Promise<Map<string, Asset>> {
  const directory = join(import.meta.dir, PACKAGED_WEB_DIR);
  const assets = new Map<string, Asset>();
  for (const name of await readdir(directory)) {
    const file = Bun.file(join(directory, name));
    assets.set(`/${name}`, { type: file.type, body: await file.bytes() });
  }
  return requireIndex(assets);
}

/** Serves the web client that build.ts placed in the npm package. */
export const packagedWeb: OpenWeb = () => {
  const web = readWeb();
  return async (pathname) => (await web).get(pathname);
};
