# uoquitoqui web client

A browser voice room. Open a link, allow the microphone, and talk with everyone else who
opened the same link. There is nothing to install and no account.

The client is plain TypeScript with no runtime dependencies. The
[server](../../apps/server/README.md) bundles it and serves it, so there is no separate build step.

## Contents

- [Run it](#run-it)
- [Use cases](#use-cases)
- [How rooms work](#how-rooms-work)
- [Controls](#controls)
- [What recovers automatically](#what-recovers-automatically)
- [Configuration](#configuration)
- [Source layout](#source-layout)
- [Limits](#limits)

## Run it

Run these commands from the repository root. You need [Bun](https://bun.sh) 1.2 or later.

```bash
bun install
```

```bash
bun run dev
```

Open `http://localhost:3000/` in a browser. To test a conversation on one computer, open
the same room in two tabs and use headphones to avoid feedback.

Browsers allow microphone access only on `https://` pages and on `localhost`. To test from
a phone or another computer, deploy the server behind TLS as described in the
[server README](../../apps/server/README.md#deploy).

## Use cases

**Share a room with a link.** Open the page, press **Sala nueva** to create a room with a
random name, and send the address bar URL to the other people. Example:
`https://voice.example.com/#k3x9q2m7ab`.

**Use a fixed room for a team.** Choose a name and bookmark it, for example
`https://voice.example.com/#standup`. The room exists whenever at least one person is in
it.

**Talk to players of a Unity build.** Join the same room name that the game uses. The web
client and the [Unity package](../unity/Packages/com.uoquitoqui.voice/README.md)
connect to each other.

**Test a Unity integration without a second device.** Keep a browser tab in the room while
you run the game in the Unity Editor.

## How rooms work

The room name is the part of the URL after `#`.

| URL | Result |
| --- | --- |
| `https://voice.example.com/` | Shows the lobby, where you type a room name or create one. |
| `https://voice.example.com/#standup` | Joins the room `standup` immediately. |

Room names use letters, digits, `-` and `_`, with 1 to 64 characters. The first person to
join creates the room. Changing the part after `#` leaves the current room and joins the
new one.

The client connects to the signaling endpoint `/ws` on the same host that served the page.

## Controls

The interface text is in Spanish.

| Control | Action |
| --- | --- |
| **Apodo** field | Your nickname. Other members see changes immediately. |
| **Silenciar** / **Activar micrófono** | Mute and unmute your microphone. |
| **Micrófono** selector | Choose the input device. The change applies during the call, without reconnecting. |
| **Salida** selector | Choose the output device. Hidden in browsers that do not support `setSinkId`. |
| **Salir** | Leave the room. The other members see you leave immediately. |

Each member row shows a highlight while that member is speaking, and the text
`reconectando` while the connection to that member is being restored.

The nickname and both device choices are saved in `localStorage` and reused on the next
visit.

## What recovers automatically

You stay in the room until you press **Salir**, change the URL or close the tab. The client
handles these events without any action from you:

| Event | What the client does |
| --- | --- |
| The network changes (Wi-Fi to mobile data, VPN on or off) | Reconnects to the server immediately and restarts ICE on every peer connection. |
| The connection to the server drops | Retries forever. The wait is at most 0.5 seconds before the first attempt and grows to at most 10 seconds. |
| The server restarts | Joins the same room again. Audio between members continues during the restart. |
| A peer connection fails | Tries an ICE restart. If the peer is still not connected after 10 seconds, replaces the connection with a new one. |
| The selected microphone is unplugged | Switches to the system default microphone. |
| The selected output device is unplugged | Switches to the system default output. |
| The tab returns to the foreground | Reconnects to the server immediately if that connection is down. |

If your connection to the server is down for more than 30 seconds (the server's
`session.resumeGraceMs`), the other members see you leave and then join again when you
return.

## Configuration

Timing values are in [`src/config.ts`](src/config.ts). Edit the file and reload the page.

| Setting | Default | Meaning |
| --- | --- | --- |
| `signaling.reconnectBaseDelayMs` | `500` | Longest wait before the first reconnection attempt. It doubles after each failure. The real wait is a random time below this value. |
| `signaling.reconnectMaxDelayMs` | `10000` | Longest wait between reconnection attempts. |
| `signaling.pingIntervalMs` | `5000` | How often the client sends `ping`. |
| `signaling.pongTimeoutMs` | `12000` | With no `pong` for this long, the client treats the socket as dead. |
| `ice.disconnectedGraceMs` | `3000` | How long a peer in the `disconnected` state may recover alone before an ICE restart. |
| `ice.retryTimeoutMs` | `10000` | A peer that is not connected after this long gets a new connection. |
| `voice.speakingThreshold` | `0.02` | Audio level (0 to 1) above which a member counts as speaking. |
| `voice.levelIntervalMs` | `100` | How often the audio level is measured. |

STUN and TURN servers are configured on the server, which sends them to the client. See
[Add a TURN server](../../apps/server/README.md#add-a-turn-server).

## Source layout

| File | Responsibility |
| --- | --- |
| `index.html`, `src/style.css` | Page markup and styles. |
| `src/main.ts` | URL routing, interface and wiring of the modules below. |
| `src/signaling.ts` | WebSocket to the server: join, reconnection, ping. |
| `src/mesh.ts` | One `RTCPeerConnection` per member: negotiation and recovery. |
| `src/devices.ts` | Microphone capture, device lists and saved choices. |
| `src/speaking.ts` | Speaking detection from audio level. |
| `src/config.ts` | Timing values. |

## Limits

- Rooms are meant for up to 8 people. The limit is the server's `room.maxMembers`.
- There is no push-to-talk, text chat or video.
- Browsers play audio only after the user interacts with the page. If you open a room link
  and hear nothing, click anywhere on the page once.
- Two members who are both behind strict NATs need a TURN server.
