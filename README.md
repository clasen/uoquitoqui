# uoquitoqui

Voice rooms over WebRTC. People who join the same room name hear each other. There are no
accounts: a room is a name, and the first person to join creates it.

Audio travels directly between the members (peer-to-peer). The server only tracks who is in
each room and relays the WebRTC setup messages. Calls recover by themselves from network
changes and server restarts, and end only when a member leaves.

## Parts

| Part | Folder | What it is | Documentation |
| --- | --- | --- | --- |
| Server | [`apps/server`](apps/server) | Signaling server. It also serves the web client. Published on npm as [`uoquitoqui`](https://www.npmjs.com/package/uoquitoqui). | [README](apps/server/README.md) |
| Web client | [`clients/web`](clients/web) | Browser voice room. The room name is the part of the URL after `#`. | [README](clients/web/README.md) |
| Unity package | [`clients/unity/Packages/com.uoquitoqui.voice`](clients/unity/Packages/com.uoquitoqui.voice) | `VoiceRoom` component for iOS and Android games. | [README](clients/unity/Packages/com.uoquitoqui.voice/README.md) |
| Protocol | [`packages/protocol`](packages/protocol) | TypeScript types of the signaling messages, shared by the server and the web client. | [Protocol reference](apps/server/README.md#protocol) |

Web and Unity clients use the same protocol, so a browser tab and a phone running a Unity
build can be in the same room.

## Quick start

### Use the published server

The npm package contains the server and the web client, already built. It runs on Node.js
20 or later and on Bun 1.2 or later.

```bash
npm install uoquitoqui
```

```js
// server.mjs
import { config, createServer } from "uoquitoqui";

const server = await createServer(config);
console.log(`listening on http://localhost:${server.port}`);
```

```bash
node server.mjs
```

Open `http://localhost:3000/#my-room` in two browser tabs and allow the microphone. Use
headphones to avoid feedback.

Browsers allow microphone access only on `https://` pages and on `localhost`. To use the
server from other devices, deploy it with TLS. See
[Deploy](apps/server/README.md#deploy) for a reverse proxy setup and for
[roster-server](https://www.npmjs.com/package/roster-server).

### Add voice to a Unity game

In the Unity Package Manager, choose **Install package from git URL** and enter:

```text
https://github.com/clasen/uoquitoqui.git?path=clients/unity/Packages/com.uoquitoqui.voice
```

Add a `VoiceRoom` component, set **Server Url** to your server, and call
`voice.Join("my-room")`. See the
[Unity package README](clients/unity/Packages/com.uoquitoqui.voice/README.md).

## Work on the repository

You need [Bun](https://bun.sh) 1.2 or later. Run these commands from the repository root.

| Command | What it does |
| --- | --- |
| `bun install` | Installs the dependencies of every workspace. |
| `bun run dev` | Starts the server on `http://localhost:3000`. It rebuilds the web client on each page load. |
| `bun test` | Runs the server tests. |
| `bun run typecheck` | Type-checks the protocol, the server and the web client. |
| `bun run build` | Builds the npm package into `apps/server/dist`. |

The folder [`clients/unity`](clients/unity) is a Unity project with a demo scene that uses
the package. The project was created with Unity 6000.2.

## How a call works

1. Each client opens a WebSocket to `/ws` on the server and sends `join` with a room name.
2. The server answers with the list of members and tells the other members about the new
   one.
3. Each pair of members creates one WebRTC connection. They exchange the setup data through
   the server.
4. Audio then flows directly between the members. If the server stops, connected calls keep
   working, and every client joins the same room again when the server returns.

Because every member sends audio to every other member, rooms are meant for up to 8 people.

## Limits

- There are no accounts and no room passwords. Anyone who knows the server address and a
  room name can join.
- The server keeps its state in memory in one process. Run one instance.
- Two members who are both behind strict NATs need a TURN server. See
  [Add a TURN server](apps/server/README.md#add-a-turn-server).
- The Unity package runs voice on iOS and Android only, not in the Editor or desktop players.

## License

[MIT](LICENSE)
