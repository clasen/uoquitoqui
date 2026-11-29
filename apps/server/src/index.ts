import { config } from "./config";
import { createServer } from "./server";

const server = await createServer(config);
console.log(`uoquitoqui listening on http://localhost:${server.port}`);
