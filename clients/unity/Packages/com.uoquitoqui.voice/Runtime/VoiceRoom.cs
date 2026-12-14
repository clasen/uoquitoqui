using System;
using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    public readonly struct VoiceMember
    {
        public readonly string PeerId;
        public readonly string Nickname;
        /// <summary>False while the member's signaling socket is down and its place is held.</summary>
        public readonly bool Connected;

        public VoiceMember(string peerId, string nickname, bool connected)
        {
            PeerId = peerId;
            Nickname = nickname;
            Connected = connected;
        }
    }

    /// <summary>
    /// Joins a voice room by name and keeps everyone connected until <see cref="Leave"/>.
    /// Network changes and server restarts are recovered automatically. Voice runs on Android and
    /// iOS; anywhere else, and whenever the voice stack of the phone breaks, <see cref="Failed"/>
    /// is raised and the room is left.
    /// </summary>
    public sealed class VoiceRoom : MonoBehaviour
    {
        // Same rule as limits.roomIdPattern in packages/protocol/src/index.ts.
        private static readonly Regex RoomPattern = new Regex("^[A-Za-z0-9_-]{1,64}$");
        // Same limit as limits.nicknameMaxLength in packages/protocol/src/index.ts.
        private const int NicknameMaxLength = 32;
        private const string NicknameKey = "uoquitoqui.nickname";
        private const string SpeakerphoneKey = "uoquitoqui.speakerphone";

        [SerializeField] private VoiceSettings settings = new VoiceSettings();

        /// <summary>Raised whenever the room, its members or a connection status changes.</summary>
        public event Action Changed;
        /// <summary>Raised when voice stops for good: microphone refused, room full or voice stack unavailable.</summary>
        public event Action<string> Failed;

        public string Room { get; private set; }
        public bool InRoom => Room != null;
        public SignalingStatus Status { get; private set; }
        public IReadOnlyCollection<VoiceMember> Members => _members.Values;

        private readonly Dictionary<string, VoiceMember> _members = new Dictionary<string, VoiceMember>();
        private NativeVoiceEngine _engine;
        private VoiceMesh _mesh;
        private SignalingClient _signaling;
        private NetworkReachability _reachability;
        private bool _muted;
        private float _nextVolumeSync;

        public static bool IsValidRoom(string room) => room != null && RoomPattern.IsMatch(room);

        private static string NicknameError(string name) =>
            string.IsNullOrEmpty(name) || name.Length > NicknameMaxLength
                ? $"Nickname must contain 1 to {NicknameMaxLength} characters"
                : null;

        /// <summary>Selectable microphones. Always empty: on phones the system chooses.</summary>
        public string[] InputDevices => Array.Empty<string>();

        /// <summary>Selected microphone. Always null, the system default.</summary>
        public string InputDevice
        {
            get => null;
            set
            {
                if (value != null) throw new ArgumentException($"'{value}' is not one of InputDevices", nameof(value));
            }
        }

        /// <summary>True on phones, where <see cref="Speakerphone"/> has an effect.</summary>
        public bool OutputSelectable => AudioRoute.Selectable;

        /// <summary>
        /// Plays voice on the loudspeaker when true; on the earpiece or a connected headset when
        /// false. Persisted across runs. Has no effect where <see cref="OutputSelectable"/> is false.
        /// </summary>
        public bool Speakerphone
        {
            get => PlayerPrefs.GetInt(SpeakerphoneKey, 1) == 1;
            set
            {
                PlayerPrefs.SetInt(SpeakerphoneKey, value ? 1 : 0);
                if (_engine != null) AudioRoute.Apply(value);
                Changed?.Invoke();
            }
        }

        public string Nickname
        {
            get
            {
                var stored = PlayerPrefs.GetString(NicknameKey, "");
                if (stored != "") return stored;
                stored = $"guest-{Guid.NewGuid().ToString("N").Substring(0, 4)}";
                PlayerPrefs.SetString(NicknameKey, stored);
                return stored;
            }
            set
            {
                var nickname = value?.Trim();
                var error = NicknameError(nickname);
                if (error != null) throw new ArgumentException(error, nameof(value));
                PlayerPrefs.SetString(NicknameKey, nickname);
                _signaling?.SetNickname(nickname);
                Changed?.Invoke();
            }
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                if (_engine != null) _engine.Muted = value;
                Changed?.Invoke();
            }
        }

        /// <summary>Microphone level of the local user, 0 while muted.</summary>
        public float LocalLevel => _engine?.LocalLevel ?? 0;

        public bool IsSpeaking(string peerId) => _mesh != null && _mesh.GetLevel(peerId) > settings.speakingThreshold;
        public bool IsLocalSpeaking => LocalLevel > settings.speakingThreshold;

        public PeerStatus GetPeerStatus(string peerId) => _mesh?.GetStatus(peerId) ?? PeerStatus.Connecting;

        public void Join(string room)
        {
            if (!IsValidRoom(room)) throw new ArgumentException($"Invalid room name '{room}'", nameof(room));
            if (InRoom) Leave();
            Room = room;
            Status = SignalingStatus.Connecting;
            Changed?.Invoke();
            StartCoroutine(JoinWhenAuthorized(room));
        }

        public void Leave()
        {
            if (!InRoom) return;
            Room = null;
            StopAllCoroutines();
            _signaling?.Stop();
            _mesh?.Close();
            if (_engine != null)
            {
                _engine.Dispose();
                AudioRoute.Release();
            }
            _signaling = null;
            _mesh = null;
            _engine = null;
            _members.Clear();
            Changed?.Invoke();
        }

        private IEnumerator JoinWhenAuthorized(string room)
        {
            var nicknameError = NicknameError(Nickname.Trim());
            if (nicknameError != null)
            {
                Fail(nicknameError);
                yield break;
            }
            var engine = NativeVoiceEngine.ForThisPlatform(settings);
            if (engine == null)
            {
                Fail("Voice is only available on Android and iOS");
                yield break;
            }
            yield return RequestMicrophone();
            if (!HasMicrophonePermission())
            {
                Fail("Microphone permission was denied");
                yield break;
            }

            // Android resets its audio streams when the route changes, so set it before recording
            // starts; iOS only honors it once the microphone is open, so it is applied again below.
            AudioRoute.Apply(Speakerphone);
            engine.Muted = _muted;
            var error = engine.Start();
            if (error != null)
            {
                AudioRoute.Release();
                Fail(error);
                yield break;
            }
            _engine = engine;
            _engine.Failed += Fail;
            AudioRoute.Apply(Speakerphone);

            _signaling = new SignalingClient(settings, room, Nickname, Guid.NewGuid().ToString("N"));
            _mesh = new VoiceMesh(settings, _engine, _signaling.Signal, () => Time.realtimeSinceStartupAsDouble);
            _mesh.StatusChanged += (peerId, status) => Changed?.Invoke();
            _signaling.StatusChanged += status =>
            {
                Status = status;
                Changed?.Invoke();
            };
            _signaling.Joined += OnJoined;
            _signaling.Received += OnReceived;
            _reachability = Application.internetReachability;
            _signaling.Start();
        }

        private void OnJoined(ServerMessage message, bool socketChanged)
        {
            _members.Clear();
            foreach (var member in message.members) Store(member);
            _mesh.HandleJoined(message, socketChanged);
            Changed?.Invoke();
        }

        private void OnReceived(ServerMessage message)
        {
            switch (message.type)
            {
                case MessageType.MemberJoined:
                    Store(message.member);
                    _mesh.Add(message.member.peerId);
                    break;
                case MessageType.MemberUpdated:
                    var cameBack = _members.TryGetValue(message.member.peerId, out var before)
                        && !before.Connected && message.member.connected;
                    Store(message.member);
                    if (cameBack) _mesh.MemberReconnected(message.member.peerId);
                    break;
                case MessageType.MemberLeft:
                    _members.Remove(message.peerId);
                    _mesh.Remove(message.peerId);
                    break;
                case MessageType.Signal:
                    _mesh.HandleSignal(message.from, message.data);
                    return;
                case MessageType.Error:
                    if (message.code == "room_full") Fail("The room is full");
                    else if (message.code == "invalid_message" && Status != SignalingStatus.Open)
                        Fail("The server rejected the join request");
                    else Debug.LogWarning($"Signaling error: {message.code}");
                    return;
            }
            Changed?.Invoke();
        }

        private void Store(MemberDto member)
        {
            _members[member.peerId] = new VoiceMember(member.peerId, member.nickname, member.connected);
        }

        private void Fail(string reason)
        {
            Leave();
            Failed?.Invoke(reason);
        }

        private void Update()
        {
            if (_signaling == null) return;
            _engine.Drain();
            // A broken voice stack leaves the room from inside Drain.
            if (_signaling == null) return;
            _mesh.Tick();
            if (Time.unscaledTime >= _nextVolumeSync)
            {
                _nextVolumeSync = Time.unscaledTime + settings.volumeSyncInterval;
                AudioRoute.Sync();
            }

            // Moving between Wi-Fi and mobile data leaves the socket on a dead route.
            var reachability = Application.internetReachability;
            if (reachability == _reachability) return;
            _reachability = reachability;
            if (reachability != NetworkReachability.NotReachable) _signaling.ReconnectNow();
        }

        private void OnApplicationFocus(bool focused)
        {
            // The system can reset the audio route while the app is in the background.
            if (focused && _engine != null) AudioRoute.Apply(Speakerphone);
        }

        private void OnDestroy()
        {
            Leave();
        }

        private static bool HasMicrophonePermission()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone);
#else
            return Application.HasUserAuthorization(UserAuthorization.Microphone);
#endif
        }

        private static IEnumerator RequestMicrophone()
        {
            if (HasMicrophonePermission()) yield break;
#if UNITY_ANDROID && !UNITY_EDITOR
            var answered = false;
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => answered = true;
            callbacks.PermissionDenied += _ => answered = true;
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone, callbacks);
            while (!answered) yield return null;
#else
            yield return Application.RequestUserAuthorization(UserAuthorization.Microphone);
#endif
        }
    }
}
