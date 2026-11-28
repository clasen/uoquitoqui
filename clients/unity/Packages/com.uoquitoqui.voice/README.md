# Uoquitoqui Voice

Voice rooms for Unity over WebRTC. A player joins a room by name and stays connected until
they leave: network changes, server restarts and unplugged microphones are recovered without
any code on your side. It talks to the uoquitoqui signaling server and to its web client.

Requires Unity 6000.0 or later. Targets iOS and Android; it also runs in the Editor and on
desktop players.

## Install

The package depends on `com.unity.webrtc` 3.0.0, which Unity installs automatically.

### From a Git URL

In Unity open **Window > Package Manager**, press **+** and choose **Install package from git
URL**. Use the repository URL with the path of the package inside it:

```text
https://github.com/<owner>/<repo>.git?path=clients/unity/Packages/com.uoquitoqui.voice
```

Append `#<tag-or-commit>` to pin a version. The same line works in `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.uoquitoqui.voice": "https://github.com/<owner>/<repo>.git?path=clients/unity/Packages/com.uoquitoqui.voice"
  }
}
```

### From a local folder

With the repository cloned next to your project, press **+** in the Package Manager, choose
**Install package from disk** and select this folder's `package.json`. Unity records it in
`Packages/manifest.json` as a `file:` reference, which you can also write by hand:

```json
{
  "dependencies": {
    "com.uoquitoqui.voice": "file:../../uoquitoqui/clients/unity/Packages/com.uoquitoqui.voice"
  }
}
```

The path is relative to your project's `Packages` folder.

## Project setup

- **iOS:** set **Player Settings > Other Settings > Microphone Usage Description**. The build
  fails without it.
- **Android:** nothing to do. The package adds the `RECORD_AUDIO` and `MODIFY_AUDIO_SETTINGS`
  permissions and asks the player for microphone access on the first join.
- The scene needs an `AudioListener`, as any scene that plays audio.

## Use

Add a `VoiceRoom` component to a GameObject and set **Server Url** to your signaling server,
for example `wss://voice.example.com/ws`.

```csharp
using Uoquitoqui.Voice;
using UnityEngine;

public sealed class Lobby : MonoBehaviour
{
    [SerializeField] private VoiceRoom voice;

    private void Start()
    {
        voice.Failed += reason => Debug.LogWarning(reason);
        voice.Changed += Refresh;
        voice.Join("my-room");
    }

    private void Refresh()
    {
        foreach (var member in voice.Members)
        {
            Debug.Log($"{member.Nickname}: {voice.GetPeerStatus(member.PeerId)}");
        }
    }
}
```

Room names use letters, digits, `-` and `_`, up to 64 characters. Everyone who joins the same
name on the same server hears each other; the first to join creates the room.

| Member | Purpose |
| --- | --- |
| `Join(room)` / `Leave()` | Enter a room; leave it for good. |
| `Members`, `GetPeerStatus(id)` | Who is in the room and the state of each connection. |
| `Status` | State of the connection to the signaling server. |
| `Muted` | Stop sending your microphone. |
| `Speakerphone` | Phones only: loudspeaker when true, earpiece or connected headset when false. |
| `OutputSelectable` | Whether `Speakerphone` has an effect on this platform. |
| `InputDevices`, `InputDevice` | List and choose the microphone; `null` is the system default. |
| `Nickname` | Name shown to the other members. |
| `IsSpeaking(id)`, `IsLocalSpeaking` | Voice activity, for UI indicators. |
| `Changed`, `Failed` | Something to redraw; a join that cannot succeed (no microphone, room full). |

`Speakerphone`, `InputDevice` and `Nickname` are saved in `PlayerPrefs`.

## Limits

- Rooms are peer-to-peer meshes meant for up to 8 people.
- Desktop players always use the system default output device.
- On Android, while the earpiece is selected the media volume follows the call volume, so the
  hardware keys keep working. The previous media volume is restored on leave.
- There is no echo cancellation yet: on loudspeaker, other members can hear themselves.
- Two networks behind strict NATs need a TURN server configured on the signaling server.
