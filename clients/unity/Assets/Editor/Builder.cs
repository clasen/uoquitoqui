using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine.Rendering;

/// <summary>Command-line builds of the demo scene: unity build --execute-method Builder.BuildAndroid.</summary>
public static class Builder
{
    private static readonly string[] Scenes = { "Assets/Scenes/SampleScene.unity" };

    public static void BuildAndroid()
    {
        // Vulkan crashes at startup on some older devices; OpenGL ES 3 runs everywhere we target.
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
        Build(BuildTarget.Android, "Builds/uoquitoqui.apk");
    }

    public static void BuildIOS()
    {
        Build(BuildTarget.iOS, "Builds/ios");
    }

    private static void Build(BuildTarget target, string output)
    {
        var report = BuildPipeline.BuildPlayer(Scenes, output, target, BuildOptions.Development);
        if (report.summary.result != BuildResult.Succeeded)
        {
            throw new BuildFailedException($"{target} build finished with {report.summary.result}");
        }
    }
}
