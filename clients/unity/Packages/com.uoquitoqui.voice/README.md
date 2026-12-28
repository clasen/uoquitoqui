# Uoquitoqui Voice

Voice rooms for Unity over WebRTC. A player joins a room by name and stays connected until
they leave. The package recovers from network changes and server restarts, with no code on
your side.

It connects to the [uoquitoqui server](../../../../apps/server/README.md) and is compatible
with the [web client](../../../web/README.md): Unity players and browser users in
the same room hear each other.

Requires Unity 6000.0 or later. Voice runs on iOS and Android. In the Editor and in desktop
players the package compiles, and `Join` reports through `Failed` that voice is not
available.

## Contents

- [Install](#install)
- [Project setup](#project-setup)
- [Quick start](#quick-start)
- [Use cases](#use-cases)
- [API](#api)
- [Settings](#settings)
- [What recovers automatically](#what-recovers-automatically)
- [WebRTC library](#webrtc-library)
- [Limits](#limits)

## Install

The package has no dependencies. It carries the WebRTC library it uses on each platform.

### From a Git URL

In Unity, open **Window > Package Manager**, press **+** and choose **Install package from
git URL**. Enter the repository URL followed by the path of the package inside it:

```text
https://github.com/clasen/uoquitoqui.git?path=clients/unity/Packages/com.uoquitoqui.voice
```

To pin a version, add `#<tag-or-commit>` at the end. The same line works in
`Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.uoquitoqui.voice": "https://github.com/clasen/uoquitoqui.git?path=clients/unity/Packages/com.uoquitoqui.voice"
  }
}
```

### From a local folder

Clone the repository next to your project. In the Package Manager, press **+**, choose
**Install package from disk** and select the `package.json` file in this folder. Unity
records the package in `Packages/manifest.json` as a `file:` reference. You can also write
that reference by hand:

```json
{
  "dependencies": {
    "com.uoquitoqui.voice": "file:../../uoquitoqui/clients/unity/Packages/com.uoquitoqui.voice"
  }
}
```

The path is relative to the `Packages` folder of your project.

## Project setup

- **iOS:** set **Player Settings > Other Settings > Microphone Usage Description**. The
  build fails without it. Build for devices: the WebRTC framework has no simulator slice.
  The WebRTC framework references the camera API, so the App Store requires a camera purpose
  string even though voice never opens the camera. The package adds one in English when
  **Camera Usage Description** is empty. Fill in that field to use your own text.
- **Android:** no setup. The package adds the `RECORD_AUDIO` and `MODIFY_AUDIO_SETTINGS`
  permissions and asks the player for microphone access on the first join. Any graphics
  API works, Vulkan included.

## Quick start

1. Add a `VoiceRoom` component to a GameObject.
2. Set **Server Url** to your signaling server, for example `wss://voice.example.com/ws`.
   For a server on your own computer, use `ws://localhost:3000/ws`.
3. Call `Join` with a room name.

```csharp
using Uoquitoqui.Voice;
using UnityEngine;

public sealed class Lobby : MonoBehaviour
{
    [SerializeField] private VoiceRoom voice;

    private void Start()
    {
        voice.Failed += reason => Debug.LogWarning($"Voice failed: {reason}");
        voice.Join("my-room");
    }

    private void OnDestroy()
    {
        voice.Leave();
    }
}
```

Everyone who joins the same room name on the same server hears each other. The first
player to join creates the room. Room names use letters, digits, `-` and `_`, with 1 to 64
characters. `Join` throws `ArgumentException` for any other name.

To check your integration without a second device, open the web client in a browser and
join the same room.

## Use cases

### Voice for a match or lobby

Use the identifier of your match as the room name. Players in the same match are then in
the same voice room.

```csharp
public void OnMatchStarted(string matchId)
{
    voice.Nickname = playerName;
    voice.Join($"match-{matchId}");
}

public void OnMatchEnded()
{
    voice.Leave();
}
```

Calling `Join` while already in a room leaves that room first.

### Member list with speaking indicators

`Changed` fires when the member list or a connection status changes. Speaking state
changes many times per second and does not fire `Changed`, so read it every frame.

```csharp
private void OnEnable() => voice.Changed += Rebuild;
private void OnDisable() => voice.Changed -= Rebuild;

private void Rebuild()
{
    foreach (var member in voice.Members)
    {
        var status = member.Connected ? voice.GetPeerStatus(member.PeerId) : PeerStatus.Reconnecting;
        Debug.Log($"{member.Nickname}: {status}");
    }
}

private void Update()
{
    localIcon.enabled = voice.IsLocalSpeaking;
    foreach (var member in voice.Members)
    {
        icons[member.PeerId].enabled = voice.IsSpeaking(member.PeerId);
    }
}
```

`Members` does not include the local player.

### Mute button

```csharp
public void ToggleMute()
{
    voice.Muted = !voice.Muted;
    muteLabel.text = voice.Muted ? "Unmute" : "Mute";
}
```

`Muted` can be set before `Join`. The value is not saved between runs.

### Loudspeaker or earpiece on phones

On iOS and Android, `Speakerphone` selects where voice plays. `true` is the loudspeaker.
`false` is the earpiece, or a wired or Bluetooth headset when one is connected.

```csharp
private void Start()
{
    speakerToggle.gameObject.SetActive(voice.OutputSelectable);
    speakerToggle.isOn = voice.Speakerphone;
    speakerToggle.onValueChanged.AddListener(on => voice.Speakerphone = on);
}
```

A connected wired or Bluetooth headset takes precedence over the loudspeaker.

`OutputSelectable` is `false` in the Editor and in desktop players.

### Microphone

The system uses the built-in microphone, or the one of a connected headset. `InputDevices`
is always empty and `InputDevice` is always `null`.

### Handle a failure

`Failed` fires when voice cannot start or cannot go on. The component has already left the
room when your handler runs, and the game keeps running. Call `Join` again to retry. The
possible reasons are:

| Reason | Cause |
| --- | --- |
| `Voice is only available on Android and iOS` | `Join` was called in the Editor or in a desktop player. |
| `Microphone permission was denied` | The player refused microphone access. |
| `The room is full` | The room already has the server's maximum number of members. |
| A message that starts with `WebRTC could not start` | The WebRTC library could not load or open the audio devices. |
| Any other message | The WebRTC library or the audio of the phone stopped working during the call, for example when another app takes the microphone. |

```csharp
voice.Failed += reason => errorLabel.text = reason;
```

No failure of the voice library closes the app: every call into it is contained and ends
in `Failed`.

A server that is unreachable does not fire `Failed`. The component keeps retrying and
`Status` stays at `Connecting`.

## API

All members belong to the `VoiceRoom` component.

| Member | Type | Purpose |
| --- | --- | --- |
| `Join(room)` | method | Enter a room. |
| `Leave()` | method | Leave the room. The other members see you leave immediately. |
| `Room` | `string` | Current room name, or `null` when not in a room. |
| `InRoom` | `bool` | `true` between `Join` and `Leave`. |
| `Status` | `SignalingStatus` | Connection to the server: `Connecting`, `Open` or `Reconnecting`. |
| `Members` | collection of `VoiceMember` | The other members. Each has `PeerId`, `Nickname` and `Connected`. |
| `GetPeerStatus(peerId)` | `PeerStatus` | Audio connection to one member: `Connecting`, `Connected` or `Reconnecting`. |
| `Muted` | `bool` | When `true`, your microphone is not sent. |
| `Speakerphone` | `bool` | Phones only. Loudspeaker when `true`, earpiece or headset when `false`. Default `true`. |
| `OutputSelectable` | `bool` | `true` on iOS and Android, where `Speakerphone` has an effect. |
| `InputDevices` | `string[]` | Always empty: the system chooses the microphone. |
| `InputDevice` | `string` | Always `null`, the system default. |
| `Nickname` | `string` | Name shown to the other members. Must be 1 to 32 characters after trimming. Default `guest-` plus four random characters. |
| `LocalLevel` | `float` | Your microphone level, from 0 to 1. It is 0 while muted. |
| `IsLocalSpeaking` | `bool` | `true` while your level is above the speaking threshold. |
| `IsSpeaking(peerId)` | `bool` | `true` while that member's level is above the speaking threshold. |
| `IsValidRoom(room)` | static `bool` | `true` when `Join` accepts the name. |
| `Changed` | event | The room, the member list or a connection status changed. |
| `Failed` | event with a `string` reason | Voice could not start or stopped, and the room was left. |

`Speakerphone` and `Nickname` are saved in `PlayerPrefs` and reused on the
next run.

`VoiceMember.Connected` is `false` while that member's connection to the server is down and
the server is holding its place. The member normally returns within 30 seconds or is
removed from `Members`.

## Settings

The settings appear in the Inspector of the `VoiceRoom` component. Times are in seconds.

| Setting | Default | Meaning |
| --- | --- | --- |
| Server Url | `ws://localhost:3000/ws` | WebSocket address of the signaling server. Use `wss://` in production. |
| Reconnect Base Delay | `0.5` | Longest wait before the first reconnection attempt. It doubles after each failure. |
| Reconnect Max Delay | `10` | Longest wait between reconnection attempts. |
| Ping Interval | `5` | How often the client sends `ping` to the server. |
| Pong Timeout | `12` | With no `pong` for this long, the client treats the socket as dead. |
| Ice Disconnected Grace | `3` | How long a disconnected peer may recover alone before an ICE restart. |
| Ice Retry Timeout | `10` | A peer that is not connected after this long gets a new connection. |
| Speaking Threshold | `0.02` | Audio level (0 to 1) above which a member counts as speaking. |
| Level Poll Interval | `0.1` | How often the levels behind `LocalLevel` and `IsSpeaking` are read. |
| Volume Sync Interval | `0.25` | How often to check the audio route and, on Android, match media volume to call volume. |

STUN and TURN servers are configured on the server, which sends them to the client.

## What recovers automatically

The player stays in the room until you call `Leave` or the component is destroyed.

| Event | What the package does |
| --- | --- |
| The network changes (Wi-Fi to mobile data) | Reconnects to the server immediately and restores each audio connection. |
| The connection to the server drops | Retries forever, with waits that grow up to Reconnect Max Delay. |
| The server restarts | Joins the same room again. Audio between members continues during the restart. |
| An audio connection fails | Tries an ICE restart, then replaces the connection after Ice Retry Timeout. |
| The app returns to the foreground | Applies the selected audio output again. |

## WebRTC library

Voice uses the WebRTC library directly, audio only, through a small bridge on each platform.
`Runtime/Plugins` carries prebuilt binaries from the
[webrtc-sdk](https://github.com/webrtc-sdk) builds, version 150.7871.08:

- **Android:** `livekit-webrtc-150.7871.08.aar`, the `io.github.webrtc-sdk:android-prefixed`
  artifact from Maven Central, repacked with the `arm64-v8a` and `armeabi-v7a` libraries
  only. Its classes are in the `livekit.org.webrtc` package, so they do not clash with
  another WebRTC library in the same app.
- **iOS:** `LiveKitWebRTC.framework`, the `ios-arm64` slice of the
  [webrtc-xcframework](https://github.com/livekit/webrtc-xcframework) release.

The library is loaded when the player first joins a room, not when the app starts, and it
never touches the graphics of the game. Licenses are in `Third Party Notices.md`.

## Limits

- Rooms are peer-to-peer meshes meant for up to 8 people.
- Voice runs on iOS and Android only.
- WebRTC owns the microphone and the speaker during a call, and cancels echo, suppresses
  noise and adjusts the microphone gain as browsers do. Its echo canceller removes the
  voices of the other members. The sound of the game itself is left to the voice call path
  of the phone.
- `LocalLevel` and `IsLocalSpeaking` stay at 0 while no other member is in the room: the
  microphone opens when the first audio connection starts.
- When the microphone or the speaker stops working during a call, for example because
  another app takes it, the room is left and `Failed` fires. Call `Join` again to return.
- On Android, the phone stays in its voice call audio mode during a call. The media volume
  follows the call volume so that the hardware volume keys work, and the previous media
  volume is restored on `Leave`.
- On iOS, the audio session stays in voice chat mode during a call, so other game audio can
  sound quieter.
- Two players who are both behind strict NATs need a TURN server configured on the
  signaling server.
