import { config } from "./src/config";
import { createSite } from "./src/site";
import { sourceWeb } from "./src/web-source";

/** Site entry for roster-server: register this directory to a domain. */
export default createSite(config, sourceWeb);
