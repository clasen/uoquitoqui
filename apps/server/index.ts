import { config } from "./src/config";
import { createSite } from "./src/site";

/** Site entry for roster-server: register this directory to a domain. */
export default createSite(config);
