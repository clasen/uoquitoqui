# Uoquitoqui Voice

Voice rooms for Unity over WebRTC. A player joins a room by name and stays connected until
they leave. The package recovers from network changes, server restarts and unplugged
microphones, with no code on your side.

It connects to the [uoquitoqui server](../../../../apps/server/README.md) and is compatible
with the [web client](../../../web/README.md): Unity players and browser users in
the same room hear each other.

Requires Unity 6000.0 or later. The target platforms are iOS and Android. The package also
runs in the Editor and in desktop players.

## Contents

- [Install](#install)
- [Project setup](#project-setup)
- [Quick start](#quick-start)
- [Use cases](#use-cases)
- [API](#api)
- [Settings](#settings)
- [What recovers automatically](#what-recovers-automatically)
- [Limits](#limits)

## Install

The package depends on `com.unity.webrtc` 3.0.0. Unity installs it automatically.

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
  build fails without it.
- **Android:** no setup. The package adds the `RECORD_AUDIO` and `MODIFY_AUDIO_SETTINGS`
  permissions and asks the player for microphone access on the first join.
- **All platforms:** the scene needs an `AudioListener`, as in any scene that plays audio.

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

`OutputSelectable` is `false` in the Editor and in desktop players, where `Speakerphone`
has no effect and audio plays on the system default output.

### Microphone selection

```csharp
foreach (var device in voice.InputDevices)
{
    Debug.Log(device);
}

voice.InputDevice = voice.InputDevices[0]; // Use a specific microphone.
voice.InputDevice = null;                  // Use the system default.
```

The change applies during a call, without reconnecting.

On iOS and Android `InputDevices` is empty: the system uses the built-in microphone, or the
one of a connected headset.

### Handle a failed join

`Failed` fires when a join cannot succeed. The component has already left the room when
your handler runs. The possible reasons are:

| Reason | Cause |
| --- | --- |
| `Microphone permission was denied` | The player refused microphone access. |
| `No microphone found` | A desktop device has no microphone. |
| `The room is full` | The room already has the server's maximum number of members. |

```csharp
voice.Failed += reason => errorLabel.text = reason;
```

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
| `InputDevices` | `string[]` | Names of the selectable microphones. Empty on iOS and Android. |
| `InputDevice` | `string` | Selected microphone. `null` is the system default. |
| `Nickname` | `string` | Name shown to the other members. Default `guest-` plus four random characters. |
| `LocalLevel` | `float` | Your microphone level, from 0 to 1. It is 0 while muted. |
| `IsLocalSpeaking` | `bool` | `true` while your level is above the speaking threshold. |
| `IsSpeaking(peerId)` | `bool` | `true` while that member's level is above the speaking threshold. |
| `IsValidRoom(room)` | static `bool` | `true` when `Join` accepts the name. |
| `Changed` | event | The room, the member list or a connection status changed. |
| `Failed` | event with a `string` reason | A join failed and will not be retried. |

`Speakerphone`, `InputDevice` and `Nickname` are saved in `PlayerPrefs` and reused on the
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
| Microphone Sample Rate | `48000` | Capture rate in Hz. |
| Microphone Stall Timeout | `1` | A microphone that delivers too few samples during this time is reopened. |
| Microphone Automatic Gain | on | iOS and Android only. Brings a quiet or distant voice up to a common level, as browsers do. |
| Microphone Min Gain | `10` | Automatic gain, in dB, applied even to a voice that is already loud. |
| Microphone Max Gain | `30` | Most automatic gain, in dB, a quiet voice can get. |
| Speaking Threshold | `0.02` | Audio level (0 to 1) above which a member counts as speaking. |
| Volume Sync Interval | `0.25` | Android only. How often the media volume is matched to the call volume and a headset change is picked up. |

STUN and TURN servers are configured on the server, which sends them to the client.

## What recovers automatically

The player stays in the room until you call `Leave` or the component is destroyed.

| Event | What the package does |
| --- | --- |
| The network changes (Wi-Fi to mobile data) | Reconnects to the server immediately and restores each audio connection. |
| The connection to the server drops | Retries forever, with waits that grow up to Reconnect Max Delay. |
| The server restarts | Joins the same room again. Audio between members continues during the restart. |
| An audio connection fails | Tries an ICE restart, then replaces the connection after Ice Retry Timeout. |
| The microphone in use is unplugged or stalls | Reopens it, or switches to the system default microphone. |
| The app returns to the foreground | Applies the selected audio output again. |

## Echo cancellation plugin

`Runtime/Plugins` carries `uoquitoqui_aec`, a prebuilt native library for Android (arm64-v8a
and armeabi-v7a), iOS and the macOS Editor. It is the audio processing module of WebRTC
(echo canceller and automatic gain) behind a small C interface. To rebuild it, install meson and ninja, set `ANDROID_NDK_HOME`
and run `Native~/build.sh` on a Mac with Xcode. Licenses are in `Third Party Notices.md`.

## Limits

- Rooms are peer-to-peer meshes meant for up to 8 people.
- Echo cancellation exists on iOS and Android only. The microphone goes through the system's
  voice call path and then through the software echo canceller of WebRTC, the one browsers
  use, which takes everything Unity plays as its reference. Automatic gain is also limited
  to those platforms. The Editor and desktop players
  have none: use a headset there.
- The echo canceller listens to the scene's active `AudioListener`. Sound that does not go
  through Unity's audio, such as a native video player, is not cancelled.
- Desktop players always use the system default output device.
- On Android, the phone stays in its voice call audio mode during a call. The media volume
  follows the call volume so that the hardware volume keys work, and the previous media
  volume is restored on `Leave`.
- On iOS, the audio session stays in voice chat mode during a call, so other game audio can
  sound quieter.
- Two players who are both behind strict NATs need a TURN server configured on the
  signaling server.
