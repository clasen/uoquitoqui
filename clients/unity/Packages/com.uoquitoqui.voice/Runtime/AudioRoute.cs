using System;
using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Chooses where voice plays on phones: the loudspeaker, or the earpiece / connected headset.
    /// It also puts the phone in its voice call audio mode, which the echo cancellation of the
    /// microphone depends on. Desktop platforms always play on the system default output.
    /// </summary>
    internal static class AudioRoute
    {
        // android.media.AudioManager and android.media.AudioDeviceInfo constants.
        private const int ModeNormal = 0;
        private const int ModeInCommunication = 3;
        private const int CommunicationDeviceApiLevel = 31;
        private const int StreamVoiceCall = 0;
        private const int StreamMusic = 3;
        private const int GetDevicesOutputs = 2;
        private const int TypeBuiltinSpeaker = 2;
        private static readonly int[] HeadsetTypes =
        {
            3,  // TYPE_WIRED_HEADSET
            4,  // TYPE_WIRED_HEADPHONES
            7,  // TYPE_BLUETOOTH_SCO
            8,  // TYPE_BLUETOOTH_A2DP
            22, // TYPE_USB_HEADSET
            26, // TYPE_BLE_HEADSET
        };

        private static int? _musicVolumeBeforeCall;
        private static int _mirroredVoiceVolume = -1;
        private static bool _inCommunicationMode;
        private static bool _speakerphone;
        private static bool _loudspeaker;

        public static bool Selectable =>
            Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer;

        /// <summary>Applies the route. Call again after the microphone (re)starts or the app regains focus.</summary>
        public static void Apply(bool speakerphone)
        {
            _speakerphone = speakerphone;
            if (Application.platform == RuntimePlatform.Android) ApplyAndroid(speakerphone);
#if UNITY_IOS && !UNITY_EDITOR
            UoquitoquiSetSpeakerphone(speakerphone);
#endif
        }

        /// <summary>
        /// Follows a headset being plugged or unplugged. On Android Unity plays as media,
        /// but in communication mode the hardware volume keys change the call
        /// volume: mirrors it onto the media volume so the keys keep working.
        /// </summary>
        public static void Sync()
        {
#if UNITY_IOS && !UNITY_EDITOR
            if (_speakerphone) UoquitoquiSyncSpeakerphone();
#endif
            if (Application.platform != RuntimePlatform.Android || !_inCommunicationMode) return;
            using (var audio = GetAudioManager())
            {
                var loudspeaker = _speakerphone && !HeadsetConnected(audio);
                if (loudspeaker != _loudspeaker) SelectOutput(audio, loudspeaker);

                var voice = audio.Call<int>("getStreamVolume", StreamVoiceCall);
                if (voice == _mirroredVoiceVolume) return;
                _mirroredVoiceVolume = voice;
                _musicVolumeBeforeCall ??= audio.Call<int>("getStreamVolume", StreamMusic);

                var fraction = (float)voice / audio.Call<int>("getStreamMaxVolume", StreamVoiceCall);
                var music = Mathf.RoundToInt(fraction * audio.Call<int>("getStreamMaxVolume", StreamMusic));
                audio.Call("setStreamVolume", StreamMusic, music, 0);
            }
        }

        /// <summary>Hands audio routing and the media volume back to the system when the call ends.</summary>
        public static void Release()
        {
            if (Application.platform != RuntimePlatform.Android) return;
            using (var audio = GetAudioManager()) LeaveCommunicationMode(audio);
        }

        /// <summary>
        /// The device's echo canceller only runs in communication mode, so the whole call stays
        /// in it. A connected headset takes precedence over the loudspeaker.
        /// </summary>
        private static void ApplyAndroid(bool speakerphone)
        {
            using (var audio = GetAudioManager())
            {
                if (!_inCommunicationMode)
                {
                    _inCommunicationMode = true;
                    audio.Call("setMode", ModeInCommunication);
                }
                SelectOutput(audio, speakerphone && !HeadsetConnected(audio));
            }
        }

        /// <summary>Off the loudspeaker, the system picks a connected headset or else the earpiece.</summary>
        private static void SelectOutput(AndroidJavaObject audio, bool loudspeaker)
        {
            _loudspeaker = loudspeaker;
            if (SdkLevel() < CommunicationDeviceApiLevel)
            {
                audio.Call("setSpeakerphoneOn", loudspeaker);
                return;
            }
            if (!loudspeaker)
            {
                audio.Call("clearCommunicationDevice");
                return;
            }
            using (var devices = audio.Call<AndroidJavaObject>("getAvailableCommunicationDevices"))
            {
                var count = devices.Call<int>("size");
                for (var i = 0; i < count; i++)
                {
                    using (var device = devices.Call<AndroidJavaObject>("get", i))
                    {
                        if (device.Call<int>("getType") != TypeBuiltinSpeaker) continue;
                        audio.Call<bool>("setCommunicationDevice", device);
                        return;
                    }
                }
            }
            Debug.LogWarning("This device has no loudspeaker to route voice to");
        }

        private static bool HeadsetConnected(AndroidJavaObject audio)
        {
            var connected = false;
            foreach (var device in audio.Call<AndroidJavaObject[]>("getDevices", GetDevicesOutputs))
            {
                using (device)
                {
                    if (Array.IndexOf(HeadsetTypes, device.Call<int>("getType")) >= 0) connected = true;
                }
            }
            return connected;
        }

        private static void LeaveCommunicationMode(AndroidJavaObject audio)
        {
            if (!_inCommunicationMode) return;
            _inCommunicationMode = false;
            if (_musicVolumeBeforeCall.HasValue)
            {
                audio.Call("setStreamVolume", StreamMusic, _musicVolumeBeforeCall.Value, 0);
            }
            _musicVolumeBeforeCall = null;
            _mirroredVoiceVolume = -1;
            SelectOutput(audio, false);
            audio.Call("setMode", ModeNormal);
        }

        private static AndroidJavaObject GetAudioManager()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            {
                return activity.Call<AndroidJavaObject>("getSystemService", "audio");
            }
        }

        private static int SdkLevel()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                return version.GetStatic<int>("SDK_INT");
            }
        }

#if UNITY_IOS && !UNITY_EDITOR
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void UoquitoquiSetSpeakerphone(bool enabled);

        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void UoquitoquiSyncSpeakerphone();
#endif
    }
}
