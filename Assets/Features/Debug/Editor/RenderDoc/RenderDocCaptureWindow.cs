using System;
using System.Collections.Generic;
using System.IO;
using RealTimeOcclusion.DebugTools;
using UnityEditor;
using UnityEngine;

namespace RealTimeOcclusion.EditorTools
{
    /// <summary>
    /// フルスクリーン中の <c>SRD Game View</c> や通常の <c>GameView</c> を
    /// ワンクリックまたは遅延タイマーで RenderDoc キャプチャするための常駐 <see cref="EditorWindow"/> です。
    /// </summary>
    public sealed class RenderDocCaptureWindow : EditorWindow
    {
        private const string DelaySecondsPrefKey = "RealTimeOcclusion.RenderDocCaptureWindow.DelaySeconds";
        private const string LauncherRelativePath = "Tools/LaunchUnityWithRenderDoc.bat";
        private const string SpecLauncherRelativePath = "Tools/LaunchSpecBuildWithRenderDoc.bat";
        private const float MinDelaySeconds = 0.5f;
        private const float MaxDelaySeconds = 10.0f;

        private readonly List<EditorWindow> _targets = new List<EditorWindow>();
        private string[] _targetLabels = Array.Empty<string>();

        private bool _autoSelectPreferred = true;
        private int _selectedTargetIndex;
        private float _delaySeconds = 3.0f;
        private bool _delayCaptureFullContent;

        private bool _showSpecModeSection = true;
        private bool _showMutedItemsList;
        private bool _showStandaloneBuildSection = true;
        private Vector2 _scrollPosition;

        private bool _isDelayRunning;
        private double _delayStartTime;
        private double _delayTriggerTime;
        private EditorWindow _pendingTarget;

        private string _lastStatusMessage = string.Empty;
        private MessageType _lastStatusType = MessageType.None;

        /// <summary>
        /// RenderDoc キャプチャ用ウィンドウを開きます。
        /// </summary>
        [MenuItem("Tools/Debug/RenderDoc/RenderDoc Capture Window", false, 100)]
        public static void OpenWindow()
        {
            RenderDocCaptureWindow window = GetWindow<RenderDocCaptureWindow>("RenderDoc Capture");
            window.minSize = new Vector2(360f, 480f);
            window.Show();
        }

        private void OnEnable()
        {
            _delaySeconds = Mathf.Clamp(EditorPrefs.GetFloat(DelaySecondsPrefKey, 3.0f), MinDelaySeconds, MaxDelaySeconds);
        }

        private void OnDisable()
        {
            CancelDelayCapture();
        }

        private void OnGUI()
        {
            using (EditorGUILayout.ScrollViewScope scrollView = new EditorGUILayout.ScrollViewScope(_scrollPosition))
            {
                _scrollPosition = scrollView.scrollPosition;

                DrawStatusSection();
                EditorGUILayout.Space(6f);

                EditorWindow currentTarget = DrawTargetSection();
                EditorGUILayout.Space(6f);

                DrawImmediateCaptureSection(currentTarget);
                EditorGUILayout.Space(6f);

                DrawDelayCaptureSection(currentTarget);
                EditorGUILayout.Space(8f);

                DrawSpecProfilingSection();
                EditorGUILayout.Space(8f);

                DrawStandaloneSpecBuildSection();
                EditorGUILayout.Space(8f);

                DrawLauncherHelperSection();

                if (!string.IsNullOrEmpty(_lastStatusMessage))
                {
                    EditorGUILayout.Space(6f);
                    EditorGUILayout.HelpBox(_lastStatusMessage, _lastStatusType);
                }
            }
        }

        private void DrawStatusSection()
        {
            EditorGUILayout.LabelField("RenderDoc Status", EditorStyles.boldLabel);

            if (!RenderDocCaptureUtility.IsInstalled)
            {
                EditorGUILayout.HelpBox(
                    "RenderDoc が検出されませんでした。RenderDoc をインストールしてから Unity を再起動してください。",
                    MessageType.Error);
                return;
            }

            if (!RenderDocCaptureUtility.IsSupported)
            {
                EditorGUILayout.HelpBox(
                    "現在のグラフィックス API では RenderDoc キャプチャがサポートされていません（Windows + DirectX 11 等を推奨）。",
                    MessageType.Error);
                return;
            }

            if (RenderDocCaptureUtility.IsLoaded)
            {
                EditorGUILayout.HelpBox(
                    "RenderDoc ロード中（負荷増）: API フックにより通常より GPU/CPU 負荷が増加しています。解除するには Unity Editor を再起動してください。",
                    MessageType.Warning);
                return;
            }

            EditorGUILayout.HelpBox(
                "RenderDoc 未ロード（通常負荷）。起動中ロードは Internal-Skinning エラーが出やすいため、Tools/LaunchUnityWithRenderDoc.bat からの起動を推奨します。",
                MessageType.Info);

            using (new EditorGUI.DisabledScope(_isDelayRunning))
            {
                if (GUILayout.Button("Load RenderDoc (非推奨・Edit モード推奨)"))
                {
                    bool confirmed = EditorUtility.DisplayDialog(
                        "Load RenderDoc",
                        "起動中のグラフィックスデバイス再初期化により、Internal-Skinning エラーが発生する場合があります。\n" +
                        "安定して使う場合は Unity を閉じて Tools/LaunchUnityWithRenderDoc.bat から起動してください。\n\n" +
                        "このまま Load RenderDoc を実行しますか？",
                        "Load",
                        "Cancel");

                    if (confirmed)
                    {
                        bool loaded = RenderDocCaptureUtility.TryLoadRenderDoc(out string message);
                        SetStatus(message, loaded ? MessageType.Info : MessageType.Warning);
                    }
                }
            }
        }

        private EditorWindow DrawTargetSection()
        {
            EditorGUILayout.LabelField("Capture Target", EditorStyles.boldLabel);

            RefreshTargets();

            using (new EditorGUILayout.HorizontalScope())
            {
                _autoSelectPreferred = EditorGUILayout.ToggleLeft("Auto Select (SRD Game View 優先)", _autoSelectPreferred);
                if (GUILayout.Button("Refresh", GUILayout.Width(72f)))
                {
                    RefreshTargets();
                }
            }

            if (_targets.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "キャプチャ対象の GameView / SRD Game View が見つかりません。GameView を開いてから再試行してください。",
                    MessageType.Warning);
                return null;
            }

            EditorWindow selectedTarget;
            if (_autoSelectPreferred)
            {
                selectedTarget = RenderDocCaptureUtility.FindPreferredGameView() ?? _targets[0];
            }
            else
            {
                _selectedTargetIndex = Mathf.Clamp(_selectedTargetIndex, 0, _targets.Count - 1);
                _selectedTargetIndex = EditorGUILayout.Popup("Target Window", _selectedTargetIndex, _targetLabels);
                selectedTarget = _targets[_selectedTargetIndex];
            }

            string targetDescription = RenderDocCaptureUtility.GetWindowDisplayLabel(selectedTarget);
            EditorGUILayout.LabelField("Target", targetDescription, EditorStyles.miniLabel);

            if (RenderDocCaptureUtility.IsSRDGameView(selectedTarget))
            {
                EditorGUILayout.HelpBox(
                    "SRD Game View（フルスクリーン立体視ビュー）をターゲットとして検出しています。",
                    MessageType.None);
            }

            return selectedTarget;
        }

        private void DrawImmediateCaptureSection(EditorWindow currentTarget)
        {
            EditorGUILayout.LabelField("Immediate Capture", EditorStyles.boldLabel);

            bool canCapture = RenderDocCaptureUtility.IsLoaded && currentTarget != null && !_isDelayRunning;
            using (new EditorGUI.DisabledScope(!canCapture))
            {
                if (GUILayout.Button("Capture Frame (Render Only)  [Ctrl+Shift+F12]", GUILayout.Height(30f)))
                {
                    ExecuteCapture(currentTarget, captureFullContent: false);
                }

                if (GUILayout.Button("Capture Frame (With Editor UI)"))
                {
                    ExecuteCapture(currentTarget, captureFullContent: true);
                }
            }
        }

        private void DrawDelayCaptureSection(EditorWindow currentTarget)
        {
            EditorGUILayout.LabelField("Delayed Capture", EditorStyles.boldLabel);

            using (new EditorGUI.DisabledScope(_isDelayRunning))
            {
                float newDelay = EditorGUILayout.Slider("Delay (sec)", _delaySeconds, MinDelaySeconds, MaxDelaySeconds);
                if (!Mathf.Approximately(newDelay, _delaySeconds))
                {
                    _delaySeconds = newDelay;
                    EditorPrefs.SetFloat(DelaySecondsPrefKey, _delaySeconds);
                }

                _delayCaptureFullContent = EditorGUILayout.ToggleLeft("Editor UI を含めてキャプチャ (With Editor UI)", _delayCaptureFullContent);
            }

            if (!_isDelayRunning)
            {
                bool canStartDelay = RenderDocCaptureUtility.IsLoaded && currentTarget != null;
                using (new EditorGUI.DisabledScope(!canStartDelay))
                {
                    if (GUILayout.Button($"Capture after {_delaySeconds:0.0}s"))
                    {
                        StartDelayCapture(currentTarget);
                    }
                }
            }
            else
            {
                double now = EditorApplication.timeSinceStartup;
                double total = Math.Max(0.01, _delayTriggerTime - _delayStartTime);
                double remaining = Math.Max(0.0, _delayTriggerTime - now);
                float progress = Mathf.Clamp01((float)(1.0 - remaining / total));

                Rect barRect = EditorGUILayout.GetControlRect(false, 20f);
                EditorGUI.ProgressBar(barRect, progress, $"Capturing in {remaining:0.0}s...");

                if (GUILayout.Button("Cancel"))
                {
                    CancelDelayCapture();
                    SetStatus("遅延キャプチャをキャンセルしました。", MessageType.Info);
                }
            }
        }

        private void DrawSpecProfilingSection()
        {
            _showSpecModeSection = EditorGUILayout.Foldout(
                _showSpecModeSection,
                "Spec Profiling Mode (案 A: Editor 一時停止)",
                true,
                EditorStyles.foldoutHeader);

            if (!_showSpecModeSection)
            {
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool isActive = EditorSpecProfilingController.IsActive;
                if (isActive)
                {
                    EditorGUILayout.HelpBox(
                        $"Spec Mode 適用中（SceneView 隠蔽: {EditorSpecProfilingController.HiddenSceneViewCount} / " +
                        $"Gizmos OFF: {EditorSpecProfilingController.DisabledGizmoSceneViewCount} / " +
                        $"ランタイム停止: {EditorSpecProfilingController.RuntimeMutedCount} 件）",
                        MessageType.Info);

                    if (EditorSpecProfilingController.StandaloneSceneViewCount > 0)
                    {
                        EditorGUILayout.HelpBox(
                            $"単独ペインの SceneView が {EditorSpecProfilingController.StandaloneSceneViewCount} 個あるためタブ切替で隠せませんでした。" +
                            "このウィンドウ等を SceneView と同じ領域にドッキングするか、SceneView タブを閉じると完全に描画停止できます。",
                            MessageType.Warning);
                    }
                }
                else
                {
                    EditorGUILayout.HelpBox(
                        "シーンを変更せず、Play 中だけ SceneView・Gizmos・Selection・補助カメラを一時停止します。",
                        MessageType.None);
                }

                string toggleLabel = isActive
                    ? "Restore Normal Debug State (Spec Mode OFF)"
                    : "Enable Spec Profiling Mode (Spec Mode ON)";

                if (GUILayout.Button(toggleLabel, GUILayout.Height(26f)))
                {
                    if (isActive)
                    {
                        EditorSpecProfilingController.Restore();
                        SetStatus("Spec Mode を解除し、通常状態へ復元しました。", MessageType.Info);
                    }
                    else
                    {
                        EditorSpecProfilingController.Activate();
                        SetStatus(
                            $"Spec Mode を適用しました（SceneView 隠蔽: {EditorSpecProfilingController.HiddenSceneViewCount}, " +
                            $"Gizmos OFF: {EditorSpecProfilingController.DisabledGizmoSceneViewCount}, " +
                            $"ランタイム停止: {EditorSpecProfilingController.RuntimeMutedCount} 件）。",
                            MessageType.Info);
                    }
                }

                EditorGUILayout.Space(4f);
                EditorSpecProfilingController.AutoApplyOnPlay = EditorGUILayout.ToggleLeft(
                    "Play 開始時に自動で Spec Mode を ON",
                    EditorSpecProfilingController.AutoApplyOnPlay);

                using (new EditorGUI.DisabledScope(isActive))
                {
                    EditorSpecProfilingController.HideSceneViewBySwitchingTab = EditorGUILayout.ToggleLeft(
                        "SceneView タブを裏に隠す",
                        EditorSpecProfilingController.HideSceneViewBySwitchingTab);
                    EditorSpecProfilingController.DisableSceneViewGizmos = EditorGUILayout.ToggleLeft(
                        "SceneView Gizmos OFF",
                        EditorSpecProfilingController.DisableSceneViewGizmos);
                    EditorSpecProfilingController.ClearSelection = EditorGUILayout.ToggleLeft(
                        "Selection クリア (Camera Preview 停止)",
                        EditorSpecProfilingController.ClearSelection);
                    EditorSpecProfilingController.ApplyRuntimeMute = EditorGUILayout.ToggleLeft(
                        "補助カメラ・デバッグオブジェクト停止",
                        EditorSpecProfilingController.ApplyRuntimeMute);
                }

                IReadOnlyList<string> mutedItems = SpecProfilingRuntimeGate.MutedDescriptions;
                if (SpecProfilingRuntimeGate.IsActive && mutedItems.Count > 0)
                {
                    _showMutedItemsList = EditorGUILayout.Foldout(
                        _showMutedItemsList,
                        $"ミュート中オブジェクト一覧 ({mutedItems.Count} 件)",
                        true);
                    if (_showMutedItemsList)
                    {
                        EditorGUI.indentLevel++;
                        for (int i = 0; i < mutedItems.Count; i++)
                        {
                            EditorGUILayout.LabelField("• " + mutedItems[i], EditorStyles.miniLabel);
                        }
                        EditorGUI.indentLevel--;
                    }
                }

                if (GUILayout.Button("SpecProfilingSettings を開く / 作成"))
                {
                    EditorSpecProfilingController.EnsureAndSelectSettingsAsset();
                }
            }
        }

        private void DrawStandaloneSpecBuildSection()
        {
            _showStandaloneBuildSection = EditorGUILayout.Foldout(
                _showStandaloneBuildSection,
                "Standalone Spec Build (案 B: ノイズ完全ゼロ)",
                true,
                EditorStyles.foldoutHeader);

            if (!_showStandaloneBuildSection)
            {
                return;
            }

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                bool buildExists = SpecBuildUtility.SpecBuildExists();
                EditorGUILayout.LabelField(
                    "Build Status",
                    buildExists ? $"Ready ({SpecBuildUtility.GetLastBuildTimeText()})" : "未ビルド",
                    EditorStyles.miniLabel);

                using (new EditorGUI.DisabledScope(EditorApplication.isPlaying || _isDelayRunning))
                {
                    if (GUILayout.Button("Build Spec Player (Win64 Dev)", GUILayout.Height(26f)))
                    {
                        bool ok = SpecBuildUtility.TryBuildSpecPlayer(out _, out string message);
                        SetStatus(message, ok ? MessageType.Info : MessageType.Warning);
                    }
                }

                using (new EditorGUI.DisabledScope(!buildExists))
                {
                    if (GUILayout.Button("Launch in RenderDoc GUI (.cap)"))
                    {
                        bool ok = SpecBuildUtility.TryLaunchInRenderDocGui(out string message);
                        SetStatus(message, ok ? MessageType.Info : MessageType.Warning);
                    }

                    if (GUILayout.Button("Launch Direct (F12 Capture)"))
                    {
                        bool ok = SpecBuildUtility.TryLaunchDirectWithRenderDocCmd(out string message);
                        SetStatus(message, ok ? MessageType.Info : MessageType.Warning);
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Open Build Folder"))
                    {
                        string exePath = SpecBuildUtility.GetSpecBuildExePath();
                        if (File.Exists(exePath))
                        {
                            EditorUtility.RevealInFinder(exePath);
                        }
                        else
                        {
                            string buildDir = SpecBuildUtility.GetSpecBuildDir();
                            Directory.CreateDirectory(buildDir);
                            EditorUtility.RevealInFinder(buildDir);
                        }
                    }

                    string specLauncherPath = GetProjectRelativeFullPath(SpecLauncherRelativePath);
                    using (new EditorGUI.DisabledScope(!File.Exists(specLauncherPath)))
                    {
                        if (GUILayout.Button("Reveal Spec Launcher (.bat)"))
                        {
                            EditorUtility.RevealInFinder(specLauncherPath);
                        }
                    }
                }
            }
        }

        private void DrawLauncherHelperSection()
        {
            EditorGUILayout.LabelField("Launcher Helper (-load-renderdoc)", EditorStyles.boldLabel);

            string launcherFullPath = GetProjectRelativeFullPath(LauncherRelativePath);
            bool exists = File.Exists(launcherFullPath);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(LauncherRelativePath, EditorStyles.miniLabel);
                using (new EditorGUI.DisabledScope(!exists))
                {
                    if (GUILayout.Button("Reveal Launcher (.bat)", GUILayout.Width(150f)))
                    {
                        EditorUtility.RevealInFinder(launcherFullPath);
                    }
                }
            }

            if (!exists)
            {
                EditorGUILayout.HelpBox($"{LauncherRelativePath} が見つかりません。", MessageType.Warning);
            }
        }

        private void RefreshTargets()
        {
            RenderDocCaptureUtility.CollectCaptureTargets(_targets);

            if (_targetLabels.Length != _targets.Count)
            {
                _targetLabels = _targets.Count == 0 ? Array.Empty<string>() : new string[_targets.Count];
            }

            for (int i = 0; i < _targets.Count; i++)
            {
                _targetLabels[i] = RenderDocCaptureUtility.GetWindowDisplayLabel(_targets[i]);
            }
        }

        private void StartDelayCapture(EditorWindow target)
        {
            CancelDelayCapture();

            _pendingTarget = target;
            _delayStartTime = EditorApplication.timeSinceStartup;
            _delayTriggerTime = _delayStartTime + _delaySeconds;
            _isDelayRunning = true;

            EditorApplication.update += OnDelayUpdate;
            SetStatus($"{_delaySeconds:0.0} 秒後にキャプチャを実行します: {RenderDocCaptureUtility.GetWindowDisplayLabel(target)}", MessageType.Info);
        }

        private void CancelDelayCapture()
        {
            if (_isDelayRunning)
            {
                EditorApplication.update -= OnDelayUpdate;
                _isDelayRunning = false;
            }

            _pendingTarget = null;
        }

        private void OnDelayUpdate()
        {
            if (!_isDelayRunning)
            {
                EditorApplication.update -= OnDelayUpdate;
                return;
            }

            if (EditorApplication.timeSinceStartup < _delayTriggerTime)
            {
                Repaint();
                return;
            }

            EditorWindow target = _autoSelectPreferred
                ? (RenderDocCaptureUtility.FindPreferredGameView() ?? _pendingTarget)
                : _pendingTarget;
            bool fullContent = _delayCaptureFullContent;

            CancelDelayCapture();
            ExecuteCapture(target, fullContent);
            Repaint();
        }

        private void ExecuteCapture(EditorWindow target, bool captureFullContent)
        {
            bool ok = RenderDocCaptureUtility.TryCapture(target, captureFullContent, out string message);
            SetStatus(message, ok ? MessageType.Info : MessageType.Warning);

            if (ok)
            {
                Debug.Log($"[RenderDocCapture] {message}");
            }
            else
            {
                Debug.LogWarning($"[RenderDocCapture] {message}");
            }
        }

        private void SetStatus(string message, MessageType type)
        {
            _lastStatusMessage = $"[{DateTime.Now:HH:mm:ss}] {message}";
            _lastStatusType = type;
        }

        private static string GetProjectRelativeFullPath(string relativePath)
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(projectRoot, relativePath));
        }
    }
}

