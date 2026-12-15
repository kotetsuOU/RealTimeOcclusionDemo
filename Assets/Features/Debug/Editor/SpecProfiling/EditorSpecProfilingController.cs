using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using RealTimeOcclusion.DebugTools;
using UnityEditor;
using UnityEngine;

namespace RealTimeOcclusion.EditorTools
{
    /// <summary>
    /// Unity Editor 上で Spec 計測を行う際、シーンファイルを変更せずに
    /// <see cref="SceneView"/> の描画・Gizmos・Selection（Camera Preview）・補助カメラやデバッグオブジェクトを
    /// 一時停止し、終了時に元の状態へ自動復元するコントローラです（案 A）。
    /// </summary>
    [InitializeOnLoad]
    internal static class EditorSpecProfilingController
    {
        private const string PrefPrefix = "RealTimeOcclusion.SpecProfiling.";
        private const string AutoApplyOnPlayPrefKey = PrefPrefix + "AutoApplyOnPlay";
        private const string HideSceneViewPrefKey = PrefPrefix + "HideSceneView";
        private const string DisableGizmosPrefKey = PrefPrefix + "DisableGizmos";
        private const string ClearSelectionPrefKey = PrefPrefix + "ClearSelection";
        private const string ApplyRuntimeMutePrefKey = PrefPrefix + "ApplyRuntimeMute";

        private struct SceneViewState
        {
            public SceneView View;
            public bool WasDrawGizmos;
            public bool WasAutoRepaint;
        }

        private struct DockAreaState
        {
            public object DockArea;
            public int PreviousSelectedIndex;
        }

        private static readonly FieldInfo _parentField =
            typeof(EditorWindow).GetField("m_Parent", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Type _dockAreaType =
            typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.DockArea");
        private static readonly FieldInfo _dockPanesField =
            _dockAreaType?.GetField("m_Panes", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo _dockSelectedProperty =
            _dockAreaType?.GetProperty("selected", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        private static readonly List<SceneViewState> _savedSceneViews = new List<SceneViewState>();
        private static readonly List<DockAreaState> _savedDockAreas = new List<DockAreaState>();
        private static UnityEngine.Object[] _savedSelection;
        private static bool _didClearSelection;

        static EditorSpecProfilingController()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.quitting += OnEditorQuitting;
        }

        /// <summary>
        /// Play 開始時に自動で Spec 計測モードを有効化するかどうか（EditorPrefs 永続化）。
        /// </summary>
        public static bool AutoApplyOnPlay
        {
            get => EditorPrefs.GetBool(AutoApplyOnPlayPrefKey, false);
            set => EditorPrefs.SetBool(AutoApplyOnPlayPrefKey, value);
        }

        /// <summary>
        /// 同一 DockArea に別タブがある SceneView を別タブへ切り替えて裏に隠すかどうか。
        /// </summary>
        public static bool HideSceneViewBySwitchingTab
        {
            get => EditorPrefs.GetBool(HideSceneViewPrefKey, true);
            set => EditorPrefs.SetBool(HideSceneViewPrefKey, value);
        }

        /// <summary>
        /// すべての SceneView で Gizmos 描画と自動再描画を OFF にするかどうか。
        /// </summary>
        public static bool DisableSceneViewGizmos
        {
            get => EditorPrefs.GetBool(DisableGizmosPrefKey, true);
            set => EditorPrefs.SetBool(DisableGizmosPrefKey, value);
        }

        /// <summary>
        /// Selection をクリアして Camera Preview や OnDrawGizmosSelected を停止するかどうか。
        /// </summary>
        public static bool ClearSelection
        {
            get => EditorPrefs.GetBool(ClearSelectionPrefKey, true);
            set => EditorPrefs.SetBool(ClearSelectionPrefKey, value);
        }

        /// <summary>
        /// Play 中に <see cref="SpecProfilingRuntimeGate"/> で補助カメラ・デバッグオブジェクトを停止するかどうか。
        /// </summary>
        public static bool ApplyRuntimeMute
        {
            get => EditorPrefs.GetBool(ApplyRuntimeMutePrefKey, true);
            set => EditorPrefs.SetBool(ApplyRuntimeMutePrefKey, value);
        }

        /// <summary>
        /// 現在 Editor Spec 計測モードが適用中かどうかを返します。
        /// </summary>
        public static bool IsActive { get; private set; }

        /// <summary>
        /// タブ切替により非表示化できた SceneView の数です。
        /// </summary>
        public static int HiddenSceneViewCount { get; private set; }

        /// <summary>
        /// 同一 DockArea に他タブが無く裏に隠せなかった SceneView の数です。
        /// </summary>
        public static int StandaloneSceneViewCount { get; private set; }

        /// <summary>
        /// Gizmos 描画を OFF にした SceneView の数です。
        /// </summary>
        public static int DisabledGizmoSceneViewCount { get; private set; }

        /// <summary>
        /// ランタイム側で停止中のオブジェクト・カメラ数です。
        /// </summary>
        public static int RuntimeMutedCount =>
            SpecProfilingRuntimeGate.IsActive ? SpecProfilingRuntimeGate.MutedDescriptions.Count : 0;

        /// <summary>
        /// Spec 計測モードを適用し、Editor 上の余計な描画と対象デバッグ処理を停止します。
        /// </summary>
        public static void Activate()
        {
            if (IsActive)
            {
                Restore();
            }

            HiddenSceneViewCount = 0;
            StandaloneSceneViewCount = 0;
            DisabledGizmoSceneViewCount = 0;

            SceneView[] sceneViews = Resources.FindObjectsOfTypeAll<SceneView>();
            for (int i = 0; i < sceneViews.Length; i++)
            {
                SceneView sceneView = sceneViews[i];
                if (sceneView == null)
                {
                    continue;
                }

                if (DisableSceneViewGizmos)
                {
                    _savedSceneViews.Add(new SceneViewState
                    {
                        View = sceneView,
                        WasDrawGizmos = sceneView.drawGizmos,
                        WasAutoRepaint = sceneView.autoRepaintOnSceneChange
                    });
                    sceneView.drawGizmos = false;
                    sceneView.autoRepaintOnSceneChange = false;
                    DisabledGizmoSceneViewCount++;
                }

                if (HideSceneViewBySwitchingTab)
                {
                    if (TryHideSceneViewInDockArea(sceneView))
                    {
                        HiddenSceneViewCount++;
                    }
                    else
                    {
                        StandaloneSceneViewCount++;
                    }
                }
            }

            if (ClearSelection)
            {
                UnityEngine.Object[] current = Selection.objects;
                if (current != null && current.Length > 0)
                {
                    _savedSelection = new UnityEngine.Object[current.Length];
                    Array.Copy(current, _savedSelection, current.Length);
                    Selection.objects = Array.Empty<UnityEngine.Object>();
                    _didClearSelection = true;
                }
            }

            if (ApplyRuntimeMute && EditorApplication.isPlaying)
            {
                SpecProfilingRuntimeGate.Apply(SpecProfilingSettings.LoadOrCreateDefault());
            }

            IsActive = true;
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Spec 計測モードを解除し、退避していた SceneView・Selection・ランタイム状態を元に戻します。
        /// </summary>
        public static void Restore()
        {
            if (!IsActive)
            {
                return;
            }

            SpecProfilingRuntimeGate.Restore();

            for (int i = _savedDockAreas.Count - 1; i >= 0; i--)
            {
                DockAreaState state = _savedDockAreas[i];
                if (state.DockArea == null || _dockSelectedProperty == null)
                {
                    continue;
                }

                try
                {
                    if (_dockPanesField?.GetValue(state.DockArea) is IList panes &&
                        state.PreviousSelectedIndex >= 0 &&
                        state.PreviousSelectedIndex < panes.Count)
                    {
                        _dockSelectedProperty.SetValue(state.DockArea, state.PreviousSelectedIndex);
                    }
                }
                catch
                {
                    // DockArea が閉じられている場合などは無視して続行する
                }
            }

            for (int i = _savedSceneViews.Count - 1; i >= 0; i--)
            {
                SceneViewState state = _savedSceneViews[i];
                if (state.View == null)
                {
                    continue;
                }

                state.View.drawGizmos = state.WasDrawGizmos;
                state.View.autoRepaintOnSceneChange = state.WasAutoRepaint;
            }

            if (_didClearSelection && _savedSelection != null)
            {
                int aliveCount = 0;
                for (int i = 0; i < _savedSelection.Length; i++)
                {
                    if (_savedSelection[i] != null)
                    {
                        aliveCount++;
                    }
                }

                if (aliveCount > 0)
                {
                    UnityEngine.Object[] restored = new UnityEngine.Object[aliveCount];
                    int index = 0;
                    for (int i = 0; i < _savedSelection.Length; i++)
                    {
                        if (_savedSelection[i] != null)
                        {
                            restored[index++] = _savedSelection[i];
                        }
                    }

                    Selection.objects = restored;
                }
            }

            _savedDockAreas.Clear();
            _savedSceneViews.Clear();
            _savedSelection = null;
            _didClearSelection = false;
            HiddenSceneViewCount = 0;
            StandaloneSceneViewCount = 0;
            DisabledGizmoSceneViewCount = 0;
            IsActive = false;
            SceneView.RepaintAll();
        }

        /// <summary>
        /// <see cref="SpecProfilingSettings"/> アセットが存在しない場合は作成し、Project ウィンドウで選択します。
        /// </summary>
        public static SpecProfilingSettings EnsureAndSelectSettingsAsset()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Resources"))
            {
                AssetDatabase.CreateFolder("Assets", "Resources");
            }

            SpecProfilingSettings asset = AssetDatabase.LoadAssetAtPath<SpecProfilingSettings>(SpecProfilingSettings.DefaultAssetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<SpecProfilingSettings>();
                AssetDatabase.CreateAsset(asset, SpecProfilingSettings.DefaultAssetPath);
                AssetDatabase.SaveAssets();
                AssetDatabase.Refresh();
            }

            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
            return asset;
        }

        private static bool TryHideSceneViewInDockArea(SceneView sceneView)
        {
            if (_parentField == null || _dockAreaType == null || _dockPanesField == null || _dockSelectedProperty == null)
            {
                return false;
            }

            object parent = _parentField.GetValue(sceneView);
            if (parent == null || !_dockAreaType.IsInstanceOfType(parent))
            {
                return false;
            }

            if (!(_dockPanesField.GetValue(parent) is IList panes) || panes.Count <= 1)
            {
                return false;
            }

            int sceneViewIndex = -1;
            int preferredReplacementIndex = -1;
            int fallbackReplacementIndex = -1;

            for (int i = 0; i < panes.Count; i++)
            {
                object pane = panes[i];
                if (ReferenceEquals(pane, sceneView))
                {
                    sceneViewIndex = i;
                    continue;
                }

                if (pane is SceneView)
                {
                    continue;
                }

                if (pane is RenderDocCaptureWindow)
                {
                    preferredReplacementIndex = i;
                }
                else if (fallbackReplacementIndex < 0)
                {
                    fallbackReplacementIndex = i;
                }
            }

            int targetIndex = preferredReplacementIndex >= 0 ? preferredReplacementIndex : fallbackReplacementIndex;
            if (targetIndex < 0)
            {
                return false;
            }

            int currentSelected = (int)_dockSelectedProperty.GetValue(parent);
            if (sceneViewIndex >= 0 && currentSelected != sceneViewIndex)
            {
                // 既に別タブが前面にあるため切り替え不要
                return true;
            }

            if (!ContainsDockArea(parent))
            {
                _savedDockAreas.Add(new DockAreaState
                {
                    DockArea = parent,
                    PreviousSelectedIndex = currentSelected
                });
            }

            _dockSelectedProperty.SetValue(parent, targetIndex);
            return true;
        }

        private static bool ContainsDockArea(object dockArea)
        {
            for (int i = 0; i < _savedDockAreas.Count; i++)
            {
                if (ReferenceEquals(_savedDockAreas[i].DockArea, dockArea))
                {
                    return true;
                }
            }

            return false;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                if (AutoApplyOnPlay)
                {
                    Activate();
                }
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                if (IsActive)
                {
                    Restore();
                }
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            if (IsActive)
            {
                Restore();
            }
        }

        private static void OnEditorQuitting()
        {
            if (IsActive)
            {
                Restore();
            }
        }
    }
}

