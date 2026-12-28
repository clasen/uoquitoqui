#if UNITY_IOS
using System.IO;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.iOS.Xcode;

namespace Uoquitoqui.Voice.Editor
{
    /// <summary>
    /// Declares a camera purpose string when the app has none. The WebRTC framework references the
    /// camera API, so App Store Connect rejects the app without one (ITMS-90683), although voice
    /// never opens the camera.
    /// </summary>
    internal static class IosCameraUsageDescription
    {
        private const string Key = "NSCameraUsageDescription";
        private const string Description = "Voice chat uses only the microphone. The camera is not used.";

        // Runs last so that a purpose string written by the app or another plugin is kept.
        [PostProcessBuild(int.MaxValue)]
        private static void OnPostprocessBuild(BuildTarget target, string buildPath)
        {
            if (target != BuildTarget.iOS) return;

            var plistPath = Path.Combine(buildPath, "Info.plist");
            var plist = new PlistDocument();
            plist.ReadFromFile(plistPath);
            if (plist.root.values.TryGetValue(Key, out var current) && !string.IsNullOrWhiteSpace(current.AsString())) return;

            plist.root.SetString(Key, Description);
            plist.WriteToFile(plistPath);
        }
    }
}
#endif
