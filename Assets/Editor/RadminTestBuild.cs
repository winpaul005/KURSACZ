using UnityEditor;
using UnityEditor.Build.Reporting;

public static class RadminTestBuild
{
    public static void Build()
    {
        var report = BuildPipeline.BuildPlayer(
            EditorBuildSettings.scenes, "Builds/RadminTest/Kursacz.exe",
            BuildTarget.StandaloneWindows64, BuildOptions.Development);
        if (report.summary.result != BuildResult.Succeeded)
            throw new System.Exception("Radmin test build failed.");
    }
}
