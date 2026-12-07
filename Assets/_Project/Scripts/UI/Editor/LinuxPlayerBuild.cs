using System;
using System.IO;
using UnityEditor;

namespace OmsiMapEditor.Editor
{
    public static class LinuxPlayerBuild
    {
        private const BuildTarget Target = BuildTarget.StandaloneLinux64;
        private const string PlayerName = "OMSIMapWorks.x86_64";
        private const string OutputFolder = "Builds/Linux";

        [MenuItem("OMSI MapWorks/Build/Linux Player")]
        public static void Build()
        {
            BuildPlayer(OutputFolder, false);
        }

        // Tools/BuildLinuxRelease.sh gives the release a clean staging directory.
        public static void BuildRelease()
        {
            var stage = Environment.GetEnvironmentVariable("MAPWORKS_LINUX_RELEASE_DIR");
            if (string.IsNullOrEmpty(stage) || !Directory.Exists(stage))
                throw new InvalidOperationException("Run Tools/BuildLinuxRelease.sh to stage and package a Linux release.");

            BuildPlayer(Path.Combine(stage, "OMSI MapWorks"), true);
            File.WriteAllText(Path.Combine(stage, "version"), PlayerSettings.bundleVersion.Trim());
        }

        private static void BuildPlayer(string folder, bool release)
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, Target))
                throw new InvalidOperationException("Install Unity's Linux Build Support (Mono) module before building.");
            if (EditorUserBuildSettings.activeBuildTarget != Target)
                throw new InvalidOperationException("Switch Unity's active build target to Linux or use -buildTarget Linux64 in batch mode.");

            WindowsPlayerBuild.BuildPlayer(Target, Path.Combine(folder, PlayerName), release);
        }
    }
}
