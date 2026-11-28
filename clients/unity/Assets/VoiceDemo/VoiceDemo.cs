using Uoquitoqui.Voice;
using UnityEngine;

/// <summary>Minimal on-screen controls to try a <see cref="VoiceRoom"/>.</summary>
[RequireComponent(typeof(VoiceRoom))]
public sealed class VoiceDemo : MonoBehaviour
{
    [SerializeField] private string room = "demo";

    private const float ReferenceDpi = 110f;

    private VoiceRoom _voice;
    private string _error = "";

    private void Awake()
    {
        _voice = GetComponent<VoiceRoom>();
        _voice.Failed += reason => _error = reason;
    }

    private void OnGUI()
    {
        // IMGUI draws in pixels: scale it so the controls stay usable on phone screens.
        var scale = Mathf.Max(1f, Screen.dpi / ReferenceDpi);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        GUILayout.BeginArea(new Rect(16, 16, Screen.width / scale - 32, Screen.height / scale - 32));
        if (_voice.InRoom) DrawRoom();
        else DrawLobby();
        GUILayout.EndArea();
    }

    private void DrawLobby()
    {
        GUILayout.Label("Room");
        room = GUILayout.TextField(room, 64);
        GUI.enabled = VoiceRoom.IsValidRoom(room);
        if (GUILayout.Button("Join"))
        {
            _error = "";
            _voice.Join(room);
        }
        GUI.enabled = true;
        GUILayout.Label(_error);
    }

    private void DrawRoom()
    {
        GUILayout.Label($"{_voice.Room}  [{_voice.Status}]");

        var localNote = _voice.Muted ? "muted" : $"mic {_voice.LocalLevel:F4}";
        GUILayout.Label(Row($"{_voice.Nickname} (you)", _voice.IsLocalSpeaking, localNote));
        foreach (var member in _voice.Members)
        {
            var status = _voice.GetPeerStatus(member.PeerId);
            var note = member.Connected && status == PeerStatus.Connected ? "" : status.ToString().ToLowerInvariant();
            if (!member.Connected) note = "reconnecting";
            GUILayout.Label(Row(member.Nickname, _voice.IsSpeaking(member.PeerId), note));
        }

        GUILayout.Space(8);
        if (GUILayout.Button(_voice.Muted ? "Unmute" : "Mute")) _voice.Muted = !_voice.Muted;

        if (_voice.OutputSelectable)
        {
            var speaker = GUILayout.Toggle(_voice.Speakerphone, "Speaker");
            if (speaker != _voice.Speakerphone) _voice.Speakerphone = speaker;
        }

        GUILayout.Label("Microphone");
        DrawDevice("System default", null);
        foreach (var device in _voice.InputDevices) DrawDevice(device, device);

        GUILayout.Space(8);
        if (GUILayout.Button("Leave")) _voice.Leave();
    }

    private void DrawDevice(string label, string device)
    {
        var selected = _voice.InputDevice == device;
        if (GUILayout.Toggle(selected, label) && !selected) _voice.InputDevice = device;
    }

    private static string Row(string name, bool speaking, string note)
    {
        return $"{(speaking ? "●" : "○")} {name}  {note}";
    }
}
