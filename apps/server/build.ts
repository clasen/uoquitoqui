import { readdir, rm } from "node:fs/promises";
import { dirname, join, relative } from "node:path";
import { $ } from "bun";
import { PACKAGED_WEB_DIR } from "./src/web-packaged";
import { WEB_ENTRY } from "./src/web-source";

const PROTOCOL = "@uoquitoqui/protocol";
const root = import.meta.dir;
const dist = join(root, "dist");
const types = join(dist, "types");

await rm(dist, { recursive: true, force: true });

// The protocol workspace is inlined, so the published package depends only on ws.
const server = await Bun.build({
  entrypoints: [join(root, "src/package.ts")],
  outdir: dist,
  naming: "index.js",
  target: "node",
  external: ["ws"],
});
if (!server.success) throw new AggregateError(server.logs, "server bundle failed");

const web = await Bun.build({ entrypoints: [WEB_ENTRY], outdir: join(dist, PACKAGED_WEB_DIR), minify: true });
if (!web.success) throw new AggregateError(web.logs, "web bundle failed");

await $`bun x tsc -p ${join(root, "tsconfig.build.json")}`;

// tsc keeps the workspace specifier; point it at the declarations emitted next to these.
const protocolTypes = join(types, "packages/protocol/src/index");
for (const name of await readdir(types, { recursive: true })) {
  if (!name.endsWith(".d.ts")) continue;
  const path = join(types, name);
  const source = await Bun.file(path).text();
  if (!source.includes(`"${PROTOCOL}"`)) continue;
  const target = relative(dirname(path), protocolTypes);
  await Bun.write(path, source.replaceAll(`"${PROTOCOL}"`, `"${target.startsWith(".") ? target : `./${target}`}"`));
}

// npm packs only this folder, so the published package carries its own copy of the license.
await Bun.write(join(root, "LICENSE"), Bun.file(join(root, "../../LICENSE")));
