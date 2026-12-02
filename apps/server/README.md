# uoquitoqui server

The signaling server for uoquitoqui voice rooms. It tracks who is in each room and relays
WebRTC setup messages between members. It also serves the [web client](../../clients/web/README.md) on
the same port.

Audio never passes through this server. Members send audio directly to each other
(peer-to-peer). If the server stops, calls that are already connected keep working.

## Contents

- [Install from npm](#install-from-npm)
- [Run it from the repository](#run-it-from-the-repository)
- [Use cases](#use-cases)
- [Configuration](#configuration)
- [Deploy](#deploy)
- [Protocol](#protocol)
- [Reconnection rules](#reconnection-rules)
- [Limits](#limits)

## Install from npm

The npm package `uoquitoqui` contains this server and the web client, already built. It
runs on [Node.js](https://nodejs.org) 20 or later and on [Bun](https://bun.sh) 1.2 or
later.

```bash
npm install uoquitoqui
```

Start a server on port 3000:

```js
// server.mjs
import { config, createServer } from "uoquitoqui";

const server = await createServer(config);
console.log(`listening on http://localhost:${server.port}`);
```

```bash
node server.mjs
```

With Bun, use `bun add uoquitoqui` and `bun server.mjs`.

The package exports:

| Export | Purpose |
| --- | --- |
| `createServer(config)` | Starts an HTTP listener on `config.server.port`. Resolves to `{ port, stop() }`. |
| `createSite(config)` | Returns the site factory, to mount in [roster-server](#as-a-roster-server-site) or in your own `node:http` server. |
| `config` | The default [configuration](#configuration). Copy it and change the values that you need. |
| `SIGNALING_PATH`, `limits`, `AUDIO_PTIMES` and the message types | The [protocol](#protocol) constants and TypeScript types, for writing your own client. |

## Run it from the repository

Working on the repository needs [Bun](https://bun.sh) 1.2 or later: it runs the TypeScript
sources, builds the web client and runs the tests. The published npm package does not need
Bun. Run these commands from the repository root.

```bash
bun install
```

```bash
bun run dev
```

The server prints `uoquitoqui listening on http://localhost:3000`. It exposes two endpoints:

| Endpoint | Purpose |
| --- | --- |
| `http://localhost:3000/` | The web client. |
| `ws://localhost:3000/ws` | The signaling WebSocket, used by every client. |

Run the tests and the type check:

```bash
bun test
```

```bash
bun run typecheck
```

## Use cases

**A voice room for a small group.** Deploy the server, then share a link such as
`https://voice.example.com/#friday-game`. Everyone who opens the link is in the room
`friday-game`. Nobody needs an account.

**Voice chat inside a Unity game.** Point the [Unity package](../../clients/unity/Packages/com.uoquitoqui.voice/README.md)
at `wss://voice.example.com/ws` and call `voice.Join("match-42")`. Use your match or lobby
identifier as the room name.

**Web and Unity players in the same room.** Both clients use the same protocol. A browser
tab and a phone running the Unity build hear each other when they join the same room name.

**A client for another platform.** Implement the [protocol](#protocol) below. The server
does not care which client connects.

## Configuration

The defaults are in [`src/config.ts`](src/config.ts). With the npm package, pass your own
values:

```ts
import { config, createServer } from "uoquitoqui";

await createServer({
  ...config,
  server: { ...config.server, port: 8080 },
  room: { maxMembers: 4 },
});
```

In the repository, edit the file and restart the server.

| Setting | Default | Meaning |
| --- | --- | --- |
| `server.port` | `3000` | TCP port for HTTP and WebSocket. Not used under roster-server, which owns the listener. |
| `server.development` | `true` unless `NODE_ENV=production` | Repository only. When `true`, every page load rebuilds the web client, so edits appear on reload. When `false`, the client is built once at startup and minified. The npm package ignores this setting because its web client is already built. |
| `server.maxPayloadBytes` | `65536` | Largest WebSocket message the server accepts. |
| `server.idleTimeoutSec` | `30` | The server closes a socket that is silent for this long. |
| `room.maxMembers` | `8` | Largest number of members in one room. |
| `session.resumeGraceMs` | `30000` | How long a member keeps its place after its socket drops. |
| `ice.servers` | One public STUN server | STUN and TURN servers that clients use. |
| `ice.transportPolicy` | `"all"` | Optional. `"all"` lets members connect directly and use TURN only when needed. `"relay"` sends all audio through the TURN servers. See [Force TURN](#force-turn). |
| `audio.dtx` | `false` | `true` makes members send almost no packets while they are silent. See [Send fewer packets](#send-fewer-packets). |
| `audio.ptime` | `20` | Milliseconds of audio per packet: `10`, `20`, `40` or `60`. See [Send fewer packets](#send-fewer-packets). |

### Add a TURN server

STUN is enough for most home and office networks. Two members who are both behind strict
NATs (some mobile carriers and corporate networks) cannot connect without TURN. Add your
TURN server to `ice.servers`:

```ts
ice: {
  servers: [
    { urls: ["stun:stun.l.google.com:19302"] },
    {
      urls: ["turn:turn.example.com:3478"],
      username: "voice",
      credential: "replace-with-your-secret",
    },
  ],
},
```

The server sends this list to every client in the `joined` message, so the credential is
visible to anyone who can join a room.

### Run your own TURN server

If you do not have a TURN server, [coturn](https://github.com/coturn/coturn) is a good
choice. It is a small native program, uses little memory, and runs as a system service
without Docker. On Debian or Ubuntu:

```bash
sudo apt install coturn
```

Put this in `/etc/turnserver.conf`. Replace the realm and the password:

```ini
listening-port=3478
realm=turn.example.com
fingerprint
lt-cred-mech
user=voice:replace-with-your-secret
min-port=49152
max-port=65535
no-cli
no-multicast-peers
denied-peer-ip=10.0.0.0-10.255.255.255
denied-peer-ip=172.16.0.0-172.31.255.255
denied-peer-ip=192.168.0.0-192.168.255.255
denied-peer-ip=127.0.0.0-127.255.255.255
```

```bash
sudo systemctl enable --now coturn
```

- Open port 3478 for UDP and TCP, and ports 49152 to 65535 for UDP. Audio travels through
  the second range.
- If the machine is behind NAT, as on most cloud providers, add
  `external-ip=YOUR_PUBLIC_IP`.
- Keep the `denied-peer-ip` lines. They stop clients from using the TURN server to reach
  the private network of the machine.

Then add `turn:turn.example.com:3478` with the same user and password to `ice.servers`, and
[force TURN](#force-turn) once to check that it works.

### Force TURN

Members normally connect directly, so a call that works does not prove that your TURN server
works. To test it, set `ice.transportPolicy` to `"relay"` and restart the server:

```ts
ice: {
  servers: [
    { urls: ["turn:turn.example.com:3478"], username: "voice", credential: "replace-with-your-secret" },
  ],
  transportPolicy: "relay",
},
```

Every client then sends audio only through TURN. If two members hear each other, the TURN
server works. If they join the room but stay silent, the clients cannot reach it or it
rejects the credential.

With `"relay"`, members also do not learn each other's IP addresses. All audio then uses the
bandwidth of your TURN server.

### Send fewer packets

A TURN server works once per packet that it relays, so the packet rate limits how many calls
it can carry. By default each member sends 50 packets per second to every other member. Two
settings lower that rate:

```ts
audio: { dtx: true, ptime: 40 },
```

- `dtx` turns on Opus discontinuous transmission. A silent member sends about 5 packets per
  second.
- `ptime` sets how much audio each packet carries. `40` halves the packet rate and adds 20 ms
  of delay. A lost packet then loses twice as much audio.

The server sends these settings in the `joined` message. Clients apply them when they
negotiate a connection, so a change reaches the connections made after it.

## Deploy

Browsers allow microphone access only on `https://` pages and on `localhost`, so a
deployed server needs TLS. There are two ways to provide it:

| Method | Use it when |
| --- | --- |
| [Behind a reverse proxy](#behind-a-reverse-proxy) | You test on a host without your own domain, or you already run a proxy such as Caddy. |
| [As a roster-server site](#as-a-roster-server-site) | You host the server next to other sites with [roster-server](https://www.npmjs.com/package/roster-server), which manages the certificates. |

Both methods run the same code. The server is one site factory, `createSite`, that serves
the web client and handles the signaling WebSocket. The standalone server and roster-server both call that factory.

### Behind a reverse proxy

Start the server in production mode. This example runs from the repository. With the npm
package, run your own `server.mjs` from [Install from npm](#install-from-npm) instead.

```bash
NODE_ENV=production bun apps/server/src/index.ts
```

Example systemd unit, with the repository in `/opt/uoquitoqui`:

```ini
[Unit]
Description=uoquitoqui signaling server
After=network.target

[Service]
WorkingDirectory=/opt/uoquitoqui
Environment=NODE_ENV=production
ExecStart=/usr/local/bin/bun apps/server/src/index.ts
Restart=always

[Install]
WantedBy=multi-user.target
```

Example [Caddy](https://caddyserver.com) configuration. Caddy obtains the TLS certificate
and proxies WebSocket connections without extra settings:

```text
voice.example.com {
    reverse_proxy 127.0.0.1:3000
}
```

After this, the web client is at `https://voice.example.com/` and the signaling endpoint is
`wss://voice.example.com/ws`.

### As a roster-server site

Install the package next to your roster-server script and register the site factory for
your domain.

```bash
npm install uoquitoqui roster-server
```

```js
// server.mjs
import Roster from 'roster-server';
import { config, createSite } from 'uoquitoqui';

const roster = new Roster({
    email: 'admin@example.com',
    wwwPath: '/srv/www',
    greenlockStorePath: '/srv/greenlock.d',
    handleSignals: true
});

roster.register('voice.example.com', createSite(config));
await roster.start();
```

```bash
node server.mjs
```

roster-server obtains the certificate. The web client is then at
`https://voice.example.com/` and the signaling endpoint is `wss://voice.example.com/ws`.

To try this without certificates, pass `local: true` to `Roster` and read the address from
`roster.getUrl('voice.example.com')`.

To let roster-server discover the site and run it in its own process, save this file as
`index.ts` in a folder of your `wwwPath`, for example `/srv/www/voice.example.com/index.ts`:

```ts
import { config, createSite } from "uoquitoqui";

export default createSite({ ...config, room: { maxMembers: 4 } });
```

To run the site from a clone of the repository, register the folder that contains this
README, for example `roster.register('voice.example.com', '/opt/uoquitoqui/apps/server')`.
Run `bun install` in the clone first. In this mode the site builds the web client at
startup, which needs Bun 1.4.3 or later.

The factory also works without roster-server. It takes a host object with
`on('upgrade', listener)` and `onClose(hook)`, and returns a `(request, response)` handler
for a `node:http` server.

### One instance only

The server keeps all state in memory and needs no database. Run one instance only: two
instances do not share rooms.

## Protocol

Clients connect to `/ws` and exchange JSON text messages. Every message has a `type` field.
The TypeScript types are in [`packages/protocol/src/index.ts`](../../packages/protocol/src/index.ts)
and the npm package exports them, for example `import type { ServerMessage } from "uoquitoqui"`.

### Messages from the client

| `type` | Fields | Meaning |
| --- | --- | --- |
| `join` | `room`, `nickname`, `token` | Enter a room. Send it again after every reconnection. |
| `leave` | none | Leave the room now. The other members see you leave immediately. |
| `signal` | `to`, `data` | Send WebRTC setup data to one member of your room. |
| `ping` | none | Keep the socket alive. The server answers `pong`. |

Rules for `join`:

- `room` matches `^[A-Za-z0-9_-]{1,64}$`. The first member to join creates the room. The
  server deletes the room when the last member leaves.
- `nickname` has 1 to 32 characters after the server trims spaces.
- `token` is a secret string of at least 16 characters that the client generates, for
  example a UUID. The server derives your `peerId` from it: the first 16 hexadecimal
  characters of the SHA-256 hash of the token. The same token always gives the same
  `peerId`. Never send your token to other members.
- `join` is safe to repeat. A repeated `join` with the same token and room updates your
  nickname and attaches your current socket. A `join` with the same token and a different
  room moves you to the new room.

### Messages from the server

| `type` | Fields | Meaning |
| --- | --- | --- |
| `joined` | `peerId`, `epoch`, `resumed`, `resumeGraceMs`, `iceServers`, `iceTransportPolicy`, `audio`, `members` | Your `join` succeeded. `members` lists every other member. `audio` is `{ dtx, ptime }`: see [audio settings](#audio-settings). |
| `member.joined` | `member` | A new member entered the room. |
| `member.updated` | `member` | A member changed nickname, lost its socket or got it back. |
| `member.left` | `peerId` | A member left, or its grace period ended. |
| `signal` | `from`, `data` | WebRTC setup data from another member. |
| `pong` | none | Answer to `ping`. |
| `error` | `code` | A request failed. See the error codes below. |

A `member` object looks like this:

```json
{ "peerId": "9f86d081884c7d65", "nickname": "ana", "connected": true }
```

`connected` is `false` while the member's socket is down and the server is holding its
place.

### Signal data

`data` carries exactly one of `description` or `candidate`, plus a `generation` number:

```json
{ "generation": 0, "description": { "type": "offer", "sdp": "v=0..." } }
```

```json
{ "generation": 0, "candidate": { "candidate": "candidate:1 1 udp ...", "sdpMid": "0", "sdpMLineIndex": 0 } }
```

A `candidate` of `null` means that the sender has no more candidates.

`generation` identifies one `RTCPeerConnection` between two members. It starts at `0`. When
a side replaces a broken connection with a new one, it adds 1. The receiver applies these
rules:

- Lower than its current generation: ignore the message.
- Equal: apply the message to the current connection.
- Higher: discard the current connection, create a new one with that generation, then
  apply the message.

The server does not read `description` or `candidate`. It only checks the shape of `data`
and forwards it.

### Audio settings

`audio` in `joined` tells the client how to encode the audio that it sends:

```json
{ "dtx": false, "ptime": 20 }
```

A client applies it to every description that it receives from another member, before it
passes the description to `setRemoteDescription`:

- `dtx` is `true`: add `usedtx=1` to the `a=fmtp` line of Opus.
- `ptime` is not `20`: add `a=ptime:<ptime>` to the audio section, or replace the line that
  is there.

With `{ "dtx": false, "ptime": 20 }` the client leaves the description as it is.

### Error codes

| `code` | Cause | What the client should do |
| --- | --- | --- |
| `invalid_message` | The message is not valid JSON or breaks a rule above. | Fix the client. |
| `room_full` | The room already has `room.maxMembers` members. | Tell the user. Do not retry automatically. |
| `not_joined` | `signal` was sent before a successful `join`. | Send `join` first. |
| `peer_not_found` | The `to` member is not in your room. | Ignore it. A `member.left` message follows or has already arrived. |

### Example session

This script connects two clients to a local server and prints what each one receives. Save
it as `demo.ts` and run it with `bun demo.ts` while the server is running.

```ts
function connect(name: string, token: string): WebSocket {
  const socket = new WebSocket("ws://localhost:3000/ws");
  socket.onopen = () => {
    socket.send(JSON.stringify({ type: "join", room: "demo", nickname: name, token }));
  };
  socket.onmessage = (event) => console.log(name, "received", event.data);
  return socket;
}

const ana = connect("ana", crypto.randomUUID());
await Bun.sleep(200);
const ben = connect("ben", crypto.randomUUID());
await Bun.sleep(200);
ben.send(JSON.stringify({ type: "leave" }));
await Bun.sleep(200);
ana.close();
ben.close();
```

The output looks like this. Identifiers differ on every run, long fields are shortened
here, and the second and third lines can appear in either order:

```text
ana received {"type":"joined","peerId":"3c1f...","resumed":false,"members":[], ...}
ana received {"type":"member.joined","member":{"peerId":"a07b...","nickname":"ben","connected":true}}
ben received {"type":"joined","peerId":"a07b...","resumed":false,"members":[{"peerId":"3c1f...","nickname":"ana","connected":true}], ...}
ana received {"type":"member.left","peerId":"a07b..."}
```

In a real client, both members now create an `RTCPeerConnection` for each other and
exchange `signal` messages. Both sides may send an offer at the same time. Clients resolve
that collision with the WebRTC "perfect negotiation" pattern: the member with the smaller
`peerId` (string comparison) is the polite side and accepts the other offer.

## Reconnection rules

These rules let a call survive network changes and server restarts.

**A member's socket drops** (network change, sleep, tunnel). The server keeps the member's
place for `session.resumeGraceMs`. The other members receive `member.updated` with
`connected: false`. Then one of two things happens:

- The member reconnects in time and sends `join` with the same token. It receives `joined`
  with `resumed: true`, and the others receive `member.updated` with `connected: true`.
- The grace period ends first. The others receive `member.left`. If the member returns
  later with the same token, it enters as a new member with the same `peerId` and
  receives `resumed: false`.

**The server restarts.** The server does not save rooms to disk. Each client reconnects and
sends `join` again, which creates the room again with the same `peerId` for every member.
Clients detect the restart because `epoch` in `joined` changed. Audio between members
continues during the restart because it does not use the server.

**A signal targets a member whose socket is down.** The server drops the signal and sends
no error. The sender negotiates again when it receives `member.updated` with
`connected: true`.

**Clients must send `ping` regularly.** The server closes a socket that is silent for
`server.idleTimeoutSec`. The provided clients send `ping` every 5 seconds and reconnect
when no `pong` arrives for 12 seconds.

## Limits

- Rooms are peer-to-peer meshes. Each member uploads its audio once per other member, so
  rooms are limited to 8 members by default.
- There are no accounts and no room passwords. Anyone who knows a room name and the server
  address can join. Use room names that are hard to guess if that matters to you.
- State is in memory in one process. There is no clustering.
