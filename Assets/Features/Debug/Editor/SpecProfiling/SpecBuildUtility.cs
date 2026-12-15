using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using RealTimeOcclusion.DebugTools;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RealTimeOcclusion.EditorTools
{
    /// <summary>
    /// 案 B（Standalone Development Build によるノイズゼロ Spec 計測）向けの
    /// ビルド作成・RenderDoc 設定ファイル（<c>.cap</c>）生成・RenderDoc 起動を行うユーティリティです。
    /// </summary>
    internal static class SpecBuildUtility
    {
        private const string BuildSubDir = "Builds/SpecProfile";
        private const string ExeFileName = "RealTimeOcclusionSpec.exe";
        private const string CapFileName = "SpecProfile.cap";
        private const string CapturesSubDir = "Captures";

        /// <summary>
        /// プロジェクトルート基準のビルドディレクトリ絶対パスを返します。
        /// </summary>
        public static string GetSpecBuildDir()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(projectRoot, BuildSubDir));
        }

        /// <summary>
        /// ビルド出力先 <c>.exe</c> の絶対パスを返します。
        /// </summary>
        public static string GetSpecBuildExePath()
        {
            return Path.Combine(GetSpecBuildDir(), ExeFileName);
        }

        /// <summary>
        /// 生成する RenderDoc <c>.cap</c> ファイルの絶対パスを返します。
        /// </summary>
        public static string GetSpecCapFilePath()
        {
            return Path.Combine(GetSpecBuildDir(), CapFileName);
        }

        /// <summary>
        /// 直接キャプチャ時の <c>.rdc</c> 保存先ディレクトリを返します。
        /// </summary>
        public static string GetCapturesDir()
        {
            return Path.Combine(GetSpecBuildDir(), CapturesSubDir);
        }

        /// <summary>
        /// Spec 計測用 Standalone ビルドが既に存在するか返します。
        /// </summary>
        public static bool SpecBuildExists()
        {
            return File.Exists(GetSpecBuildExePath());
        }

        /// <summary>
        /// ビルド済み <c>.exe</c> の最終更新日時テキストを返します。
        /// </summary>
        public static string GetLastBuildTimeText()
        {
            string exePath = GetSpecBuildExePath();
            if (!File.Exists(exePath))
            {
                return "未ビルド";
            }

            return File.GetLastWriteTime(exePath).ToString("yyyy-MM-dd HH:mm:ss");
        }

        /// <summary>
        /// 現在のアクティブシーンを対象に Windows 64bit Development Build を作成します。
        /// </summary>
        public static bool TryBuildSpecPlayer(out string outputExePath, out string message)
        {
            outputExePath = GetSpecBuildExePath();

            Scene activeScene = SceneManager.GetActiveScene();
            if (string.IsNullOrEmpty(activeScene.path))
            {
                message = "アクティブなシーンが未保存です。シーンを保存してからビルドしてください。";
                return false;
            }

            if (activeScene.isDirty && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            {
                message = "シーン保存がキャンセルされたため Spec ビルドを中止しました。";
                return false;
            }

            string buildDir = GetSpecBuildDir();
            Directory.CreateDirectory(buildDir);

            BuildPlayerOptions buildOptions = new BuildPlayerOptions
            {
                scenes = new[] { activeScene.path },
                locationPathName = outputExePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            };

            BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
            if (report == null || report.summary.result != BuildResult.Succeeded)
            {
                string resultName = report != null ? report.summary.result.ToString() : "Unknown";
                message = $"Spec ビルドに失敗しました（Result: {resultName}）。Console ログを確認してください。";
                return false;
            }

            WriteRenderDocCapFile(outputExePath, out _);
            message = $"Spec ビルドが完了しました: {outputExePath} ({report.summary.totalTime.TotalSeconds:0.0}s)";
            return true;
        }

        /// <summary>
        /// 指定した実行ファイル用の RenderDoc <c>.cap</c> 設定ファイルを生成します。
        /// </summary>
        public static void WriteRenderDocCapFile(string exePath, out string capPath)
        {
            string buildDir = Path.GetDirectoryName(exePath) ?? GetSpecBuildDir();
            Directory.CreateDirectory(buildDir);
            capPath = GetSpecCapFilePath();

            string escapedExe = EscapeJsonString(exePath);
            string escapedDir = EscapeJsonString(buildDir);
            string escapedArgs = EscapeJsonString(SpecProfilingRuntimeGate.ForceEnableArg);

            string json =
                "{\r\n" +
                "  \"rdocCaptureSettings\": 1,\r\n" +
                "  \"settings\": {\r\n" +
                "    \"autoStart\": false,\r\n" +
                $"    \"commandLine\": \"{escapedArgs}\",\r\n" +
                "    \"environment\": [],\r\n" +
                $"    \"executable\": \"{escapedExe}\",\r\n" +
                "    \"inject\": false,\r\n" +
                "    \"numQueuedFrames\": 0,\r\n" +
                "    \"options\": {\r\n" +
                "      \"allowFullscreen\": true,\r\n" +
                "      \"allowVSync\": true,\r\n" +
                "      \"apiValidation\": false,\r\n" +
                "      \"captureAllCmdLists\": false,\r\n" +
                "      \"captureCallstacks\": false,\r\n" +
                "      \"captureCallstacksOnlyDraws\": false,\r\n" +
                "      \"debugOutputMute\": true,\r\n" +
                "      \"delayForDebugger\": 0,\r\n" +
                "      \"hookIntoChildren\": false,\r\n" +
                "      \"refAllResources\": false,\r\n" +
                "      \"verifyBufferAccess\": false\r\n" +
                "    },\r\n" +
                "    \"queuedFrameCap\": 0,\r\n" +
                $"    \"workingDir\": \"{escapedDir}\"\r\n" +
                "  }\r\n" +
                "}\r\n";

            File.WriteAllText(capPath, json, new UTF8Encoding(false));
        }

        /// <summary>
        /// RenderDoc GUI（<c>qrenderdoc.exe</c>）へ <c>.cap</c> を渡して開きます。
        /// </summary>
        public static bool TryLaunchInRenderDocGui(out string message)
        {
            string exePath = GetSpecBuildExePath();
            if (!File.Exists(exePath))
            {
                message = "Spec ビルドが未作成です。先に Build Spec Player を実行してください。";
                return false;
            }

            string qrenderdocPath = FindRenderDocExecutable("qrenderdoc.exe");
            if (string.IsNullOrEmpty(qrenderdocPath))
            {
                message = "qrenderdoc.exe が見つかりませんでした。RenderDoc のインストール先を確認してください。";
                return false;
            }

            WriteRenderDocCapFile(exePath, out string capPath);

            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = qrenderdocPath,
                    Arguments = $"\"{capPath}\"",
                    WorkingDirectory = Path.GetDirectoryName(qrenderdocPath) ?? GetSpecBuildDir(),
                    UseShellExecute = true
                };
                Process.Start(startInfo);
                message = "RenderDoc GUI を起動しました（Launch Application タブから Launch を押してください）。";
                return true;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError($"[SpecBuild] qrenderdoc.exe 起動エラー: {ex}");
                message = $"RenderDoc GUI の起動に失敗しました: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// <c>renderdoccmd.exe</c> 経由で Spec ビルドを直接 RenderDoc フック付き起動します。
        /// </summary>
        public static bool TryLaunchDirectWithRenderDocCmd(out string message)
        {
            string exePath = GetSpecBuildExePath();
            if (!File.Exists(exePath))
            {
                message = "Spec ビルドが未作成です。先に Build Spec Player を実行してください。";
                return false;
            }

            string renderdocCmdPath = FindRenderDocExecutable("renderdoccmd.exe");
            if (string.IsNullOrEmpty(renderdocCmdPath))
            {
                message = "renderdoccmd.exe が見つかりませんでした。RenderDoc のインストール先を確認してください。";
                return false;
            }

            string buildDir = GetSpecBuildDir();
            string capturesDir = GetCapturesDir();
            Directory.CreateDirectory(capturesDir);
            string captureTemplate = Path.Combine(capturesDir, "spec_capture");

            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo
                {
                    FileName = renderdocCmdPath,
                    Arguments =
                        $"capture -d \"{buildDir}\" -c \"{captureTemplate}\" \"{exePath}\" {SpecProfilingRuntimeGate.ForceEnableArg}",
                    WorkingDirectory = buildDir,
                    UseShellExecute = false
                };
                Process.Start(startInfo);
                message = $"Spec ビルドを RenderDoc 経由で起動しました。起動中に F12 または PrintScreen で {capturesDir} に .rdc が保存されます。";
                return true;
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError($"[SpecBuild] renderdoccmd.exe 起動エラー: {ex}");
                message = $"Spec ビルドの起動に失敗しました: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// 指定した RenderDoc 実行ファイル（例: <c>qrenderdoc.exe</c> / <c>renderdoccmd.exe</c>）を環境から探索します。
        /// </summary>
        public static string FindRenderDocExecutable(string fileName)
        {
            string envDir = Environment.GetEnvironmentVariable("RENDERDOC_DIR");
            if (!string.IsNullOrEmpty(envDir))
            {
                string envCandidate = Path.Combine(envDir, fileName);
                if (File.Exists(envCandidate))
                {
                    return envCandidate;
                }
            }

            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles))
            {
                string candidate = Path.Combine(programFiles, "RenderDoc", fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86))
            {
                string candidate = Path.Combine(programFilesX86, "RenderDoc", fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            string[] pathEntries = pathEnv.Split(Path.PathSeparator);
            for (int i = 0; i < pathEntries.Length; i++)
            {
                string dir = pathEntries[i].Trim();
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }

                try
                {
                    string candidate = Path.Combine(dir, fileName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                    // 不正な PATH エントリは無視する
                }
            }

            return null;
        }

        [MenuItem("Tools/Debug/RenderDoc/Build Spec Profiling Player (Win64 Dev)", false, 200)]
        private static void BuildSpecPlayerMenu()
        {
            if (TryBuildSpecPlayer(out _, out string message))
            {
                UnityEngine.Debug.Log($"[SpecBuild] {message}");
            }
            else
            {
                UnityEngine.Debug.LogWarning($"[SpecBuild] {message}");
            }
        }

        [MenuItem("Tools/Debug/RenderDoc/Launch Spec Build in RenderDoc GUI", false, 210)]
        private static void LaunchSpecInRenderDocGuiMenu()
        {
            if (TryLaunchInRenderDocGui(out string message))
            {
                UnityEngine.Debug.Log($"[SpecBuild] {message}");
            }
            else
            {
                UnityEngine.Debug.LogWarning($"[SpecBuild] {message}");
            }
        }

        private static string EscapeJsonString(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}

