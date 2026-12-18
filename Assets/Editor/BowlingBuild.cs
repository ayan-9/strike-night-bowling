using UnityEditor;
using UnityEngine;

public static class BowlingBuild
{
    static readonly string[] Scenes = { "Assets/Scenes/BowlingSandbox.unity" };

    [MenuItem("Tools/Bowling/Build Windows Player")]
    public static void BuildWindows() => Build(BuildTarget.StandaloneWindows64, "Builds/Windows/StrikeNight.exe");

    /// <summary>Browser build for GitHub Pages (gzip + JS decompression fallback, since Pages can't set Content-Encoding).</summary>
    [MenuItem("Tools/Bowling/Build WebGL (GitHub Pages)")]
    public static void BuildWebGL()
    {
        PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Gzip;
        PlayerSettings.WebGL.decompressionFallback = true;
        PlayerSettings.WebGL.dataCaching = true;
        PlayerSettings.runInBackground = true;
        // smaller wasm, lower build memory
        PlayerSettings.SetIl2CppCodeGeneration(UnityEditor.Build.NamedBuildTarget.WebGL, UnityEditor.Build.Il2CppCodeGeneration.OptimizeSize);
        Build(BuildTarget.WebGL, "Builds/WebGL");
    }

    static void Build(BuildTarget target, string path)
    {
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = Scenes,
            locationPathName = path,
            target = target,
            options = BuildOptions.None,
        });
        Debug.Log("[Bowling] Build " + target + " " + report.summary.result + " -> " + path);
    }
}
