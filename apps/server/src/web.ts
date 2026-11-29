import type { Config } from "./config";

export const WEB_INDEX = "/index.html";

export type Asset = { type: string; body: Uint8Array };

/** Returns the web client file served at a URL path, or undefined when there is none. */
export type WebAssets = (pathname: string) => Promise<Asset | undefined>;

export type OpenWeb = (config: Config) => WebAssets;

export function requireIndex(assets: Map<string, Asset>): Map<string, Asset> {
  if (!assets.has(WEB_INDEX)) throw new Error(`web client has no ${WEB_INDEX}`);
  return assets;
}
