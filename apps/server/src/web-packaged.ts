import { readdir, readFile } from "node:fs/promises";
import { dirname, extname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { requireIndex, type Asset, type OpenWeb } from "./web";

/** Folder name of the prebuilt web client, next to the bundled server in the npm package. */
export const PACKAGED_WEB_DIR = "web";

const CONTENT_TYPES: Record<string, string> = {
  ".html": "text/html;charset=utf-8",
  ".js": "text/javascript;charset=utf-8",
  ".css": "text/css;charset=utf-8",
};

async function readWeb(): Promise<Map<string, Asset>> {
  const directory = join(dirname(fileURLToPath(import.meta.url)), PACKAGED_WEB_DIR);
  const assets = new Map<string, Asset>();
  for (const name of await readdir(directory)) {
    const type = CONTENT_TYPES[extname(name)];
    if (!type) throw new Error(`web client file ${name} has no known content type`);
    assets.set(`/${name}`, { type, body: await readFile(join(directory, name)) });
  }
  return requireIndex(assets);
}

/** Serves the web client that build.ts placed in the npm package. */
export const packagedWeb: OpenWeb = () => {
  const web = readWeb();
  return async (pathname) => (await web).get(pathname);
};
