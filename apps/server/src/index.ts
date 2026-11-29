import { config } from "./config";
import { createServer } from "./server";
import { sourceWeb } from "./web-source";

const server = await createServer(config, sourceWeb);
console.log(`uoquitoqui listening on http://localhost:${server.port}`);
