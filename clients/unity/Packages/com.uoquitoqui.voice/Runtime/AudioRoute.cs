using UnityEngine;

namespace Uoquitoqui.Voice
{
    /// <summary>
    /// Chooses where voice plays on phones: the loudspeaker, or the earpiece / connected headset.
    /// A wired or Bluetooth headset takes precedence when the loudspeaker is off. Desktop
    /// platforms always play on the system default output.
    /// </summary>
    internal static class AudioRoute
    {
        // android.media.AudioManager and android.media.AudioDeviceInfo constants.
        private const int ModeNormal = 0;
        private const int ModeInCommunication = 3;
        private const int CommunicationDeviceApiLevel = 31;
        private const int StreamVoiceCall = 0;
        private const int StreamMusic = 3;

        private static int? _musicVolumeBeforeCall;
        private static int _mirroredVoiceVolume = -1;
        private static bool _inCommunicationMode;

        public static bool Selectable =>
            Application.platform == RuntimePlatform.Android || Application.platform == RuntimePlatform.IPhonePlayer;

        /// <summary>Applies the route. Call again after the microphone (re)starts or the app regains focus.</summary>
        public static void Apply(bool speakerphone)
        {
            if (Application.platform == RuntimePlatform.Android) ApplyAndroid(speakerphone);
#if UNITY_IOS && !UNITY_EDITOR
            UoquitoquiSetSpeakerphone(speakerphone);
#endif
        }

        /// <summary>
        /// Android only. Unity plays as media, but in communication mode the hardware volume keys
        /// change the call volume: mirror it onto the media volume so the keys keep working.
        /// Call periodically.
        /// </summary>
        public static void SyncVolume()
        {
            if (Application.platform != RuntimePlatform.Android || !_inCommunicationMode) return;
            using (var audio = GetAudioManager())
            {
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
        /// The loudspeaker is where Android already plays media, so it needs no special mode. The
        /// earpiece is only reachable in communication mode.
        /// </summary>
        private static void ApplyAndroid(bool speakerphone)
        {
            using (var audio = GetAudioManager())
            {
                if (speakerphone)
                {
                    LeaveCommunicationMode(audio);
                    return;
                }
                if (_inCommunicationMode) return;
                _inCommunicationMode = true;
                audio.Call("setMode", ModeInCommunication);
                if (SdkLevel() >= CommunicationDeviceApiLevel) audio.Call("clearCommunicationDevice");
                else audio.Call("setSpeakerphoneOn", false);
            }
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
#endif
    }
}
