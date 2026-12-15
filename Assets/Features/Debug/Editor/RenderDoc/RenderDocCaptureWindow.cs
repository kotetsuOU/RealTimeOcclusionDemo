using System;
using System.Collections.Generic;
using System.IO;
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
        private const float MinDelaySeconds = 0.5f;
        private const float MaxDelaySeconds = 10.0f;

        private readonly List<EditorWindow> _targets = new List<EditorWindow>();
        private string[] _targetLabels = Array.Empty<string>();

        private bool _autoSelectPreferred = true;
        private int _selectedTargetIndex;
        private float _delaySeconds = 3.0f;
        private bool _delayCaptureFullContent;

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
            window.minSize = new Vector2(340f, 340f);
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
            DrawStatusSection();
            EditorGUILayout.Space(6f);

            EditorWindow currentTarget = DrawTargetSection();
            EditorGUILayout.Space(6f);

            DrawImmediateCaptureSection(currentTarget);
            EditorGUILayout.Space(6f);

            DrawDelayCaptureSection(currentTarget);
            EditorGUILayout.Space(6f);

            DrawLauncherHelperSection();

            if (!string.IsNullOrEmpty(_lastStatusMessage))
            {
                EditorGUILayout.Space(6f);
                EditorGUILayout.HelpBox(_lastStatusMessage, _lastStatusType);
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

        private void DrawLauncherHelperSection()
        {
            EditorGUILayout.LabelField("Launcher Helper (-load-renderdoc)", EditorStyles.boldLabel);

            string launcherFullPath = GetLauncherFullPath();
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

        private static string GetLauncherFullPath()
        {
            string projectRoot = Path.GetDirectoryName(Application.dataPath) ?? string.Empty;
            return Path.GetFullPath(Path.Combine(projectRoot, LauncherRelativePath));
        }
    }
}

