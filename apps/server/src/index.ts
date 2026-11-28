import web from "../../web/index.html";
import { config } from "./config";
import { createServer } from "./server";

const server = createServer(config, { "/": web });
console.log(`uoquitoqui listening on http://localhost:${server.port}`);
