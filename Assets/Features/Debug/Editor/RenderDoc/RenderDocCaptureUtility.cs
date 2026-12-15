using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace RealTimeOcclusion.EditorTools
{
    /// <summary>
    /// フルスクリーン表示中の <c>SRD Game View</c> や通常の <c>GameView</c> に対して
    /// RenderDoc フレームキャプチャおよびロード状態の取得を行うエディタ用ユーティリティです。
    /// </summary>
    internal static class RenderDocCaptureUtility
    {
        /// <summary>
        /// Sony Spatial Reality Display プラグインが生成するフルスクリーン GameView のウィンドウ名です。
        /// </summary>
        public const string SRDGameViewName = "SRD Game View";

        private const BindingFlags NonPublicInstanceFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags AnyInstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly Type _gameViewType = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.GameView");
        private static readonly FieldInfo _parentField = typeof(EditorWindow).GetField("m_Parent", NonPublicInstanceFlags);
        private static readonly Type _guiViewType = typeof(UnityEditor.Editor).Assembly.GetType("UnityEditor.GUIView");
        private static readonly MethodInfo _captureSceneMethod = _guiViewType?.GetMethod("CaptureRenderDocScene", AnyInstanceFlags);
        private static readonly MethodInfo _captureFullContentMethod = _guiViewType?.GetMethod("CaptureRenderDocFullContent", AnyInstanceFlags);
        private static readonly MethodInfo _repaintImmediatelyMethod = typeof(EditorWindow).GetMethod("RepaintImmediately", AnyInstanceFlags);

        /// <summary>
        /// RenderDoc がシステムにインストールされているかを返します。
        /// </summary>
        public static bool IsInstalled => UnityEditorInternal.RenderDoc.IsInstalled();

        /// <summary>
        /// 現在のグラフィックス API および環境で RenderDoc キャプチャがサポートされているかを返します。
        /// </summary>
        public static bool IsSupported => UnityEditorInternal.RenderDoc.IsSupported();

        /// <summary>
        /// 現在 Unity Editor に RenderDoc がロードされているかを返します。
        /// </summary>
        public static bool IsLoaded => UnityEditorInternal.RenderDoc.IsLoaded();

        /// <summary>
        /// キャプチャ対象候補（SRD Game View 優先、通常 GameView）を収集します。
        /// </summary>
        public static void CollectCaptureTargets(List<EditorWindow> results)
        {
            if (results == null)
            {
                return;
            }

            results.Clear();

            if (_gameViewType == null)
            {
                return;
            }

            UnityEngine.Object[] gameViews = Resources.FindObjectsOfTypeAll(_gameViewType);
            if (gameViews == null)
            {
                return;
            }

            // SRD フルスクリーン GameView を最優先で先頭に並べる
            for (int i = 0; i < gameViews.Length; i++)
            {
                if (gameViews[i] is EditorWindow window && IsSRDGameView(window) && !results.Contains(window))
                {
                    results.Add(window);
                }
            }

            for (int i = 0; i < gameViews.Length; i++)
            {
                if (gameViews[i] is EditorWindow window && !IsSRDGameView(window) && !results.Contains(window))
                {
                    results.Add(window);
                }
            }
        }

        /// <summary>
        /// SRD Game View を優先して、現在開いている GameView を 1 つ取得します。
        /// </summary>
        public static EditorWindow FindPreferredGameView()
        {
            if (_gameViewType == null)
            {
                return null;
            }

            UnityEngine.Object[] gameViews = Resources.FindObjectsOfTypeAll(_gameViewType);
            if (gameViews == null || gameViews.Length == 0)
            {
                return null;
            }

            EditorWindow fallbackGameView = null;
            for (int i = 0; i < gameViews.Length; i++)
            {
                if (gameViews[i] is not EditorWindow window)
                {
                    continue;
                }

                if (IsSRDGameView(window))
                {
                    return window;
                }

                if (fallbackGameView == null)
                {
                    fallbackGameView = window;
                }
            }

            return fallbackGameView;
        }

        /// <summary>
        /// 指定ウィンドウが SRDisplay プラグインのフルスクリーン GameView かどうかを返します。
        /// </summary>
        public static bool IsSRDGameView(EditorWindow window)
        {
            return window != null && window.name == SRDGameViewName;
        }

        /// <summary>
        /// UI 表示用にウィンドウ種別と解像度を含むラベルを生成します。
        /// </summary>
        public static string GetWindowDisplayLabel(EditorWindow window)
        {
            if (window == null)
            {
                return "(None)";
            }

            Rect rect = window.position;
            int width = Mathf.RoundToInt(rect.width);
            int height = Mathf.RoundToInt(rect.height);

            if (IsSRDGameView(window))
            {
                return $"[SRD FullScreen] {window.name} ({width}x{height})";
            }

            string viewTitle = !string.IsNullOrEmpty(window.titleContent?.text) ? window.titleContent.text : window.name;
            return $"[GameView] {viewTitle} ({width}x{height})";
        }

        /// <summary>
        /// 指定したウィンドウのフレームを RenderDoc でキャプチャします。
        /// </summary>
        public static bool TryCapture(EditorWindow target, bool captureFullContent, out string message)
        {
            if (!IsInstalled)
            {
                message = "RenderDoc がインストールされていません。";
                return false;
            }

            if (!IsSupported)
            {
                message = "現在のグラフィックス API / 環境では RenderDoc キャプチャがサポートされていません。";
                return false;
            }

            if (!IsLoaded)
            {
                message = "RenderDoc がロードされていません。Tools/LaunchUnityWithRenderDoc.bat から -load-renderdoc 付きで起動してください。";
                return false;
            }

            if (target == null)
            {
                message = "キャプチャ対象の GameView / SRD Game View が開かれていません。";
                return false;
            }

            string targetLabel = GetWindowDisplayLabel(target);
            string modeLabel = captureFullContent ? "With Editor UI" : "Render Only";

            try
            {
                object guiView = _parentField?.GetValue(target);
                MethodInfo captureMethod = captureFullContent ? _captureFullContentMethod : _captureSceneMethod;

                if (guiView != null && captureMethod != null)
                {
                    // Unity 標準の RenderDoc カメラボタンと同じ GUIView 経由のキャプチャを優先する
                    captureMethod.Invoke(guiView, null);
                }
                else
                {
                    UnityEditorInternal.RenderDoc.BeginCaptureRenderDoc(target);
                    try
                    {
                        if (_repaintImmediatelyMethod != null)
                        {
                            _repaintImmediatelyMethod.Invoke(target, null);
                        }
                        else
                        {
                            target.Repaint();
                        }
                    }
                    finally
                    {
                        UnityEditorInternal.RenderDoc.EndCaptureRenderDoc(target);
                    }
                }

                message = $"RenderDoc キャプチャを実行しました ({modeLabel}): {targetLabel}";
                return true;
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                Debug.LogError($"[RenderDocCapture] キャプチャ中にエラーが発生しました: {inner}");
                message = $"キャプチャに失敗しました: {inner.Message}";
                return false;
            }
        }

        /// <summary>
        /// 起動済み Unity Editor への RenderDoc 動的ロードを試行します。
        /// </summary>
        public static bool TryLoadRenderDoc(out string message)
        {
            if (IsLoaded)
            {
                message = "RenderDoc は既にロードされています。";
                return true;
            }

            if (!IsInstalled)
            {
                message = "RenderDoc がインストールされていません。";
                return false;
            }

            if (!IsSupported)
            {
                message = "現在のグラフィックス API / 環境では RenderDoc がサポートされていません。";
                return false;
            }

            try
            {
                UnityEditorInternal.RenderDoc.Load();
                if (IsLoaded)
                {
                    message = "RenderDoc をロードしました（負荷増加に注意してください）。";
                    return true;
                }

                message = "RenderDoc のロードを呼び出しましたが有効化されませんでした。-load-renderdoc 起動をお試しください。";
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError($"[RenderDocCapture] Load 中にエラーが発生しました: {ex}");
                message = $"RenderDoc のロードに失敗しました: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// SRD Game View（優先）または通常の GameView をショートカットキーで即時キャプチャします。
        /// </summary>
        [MenuItem("Tools/Debug/RenderDoc/Capture SRD or GameView %#F12", false, 110)]
        private static void CapturePreferredGameViewMenu()
        {
            EditorWindow target = FindPreferredGameView();
            if (TryCapture(target, captureFullContent: false, out string message))
            {
                Debug.Log($"[RenderDocCapture] {message}");
            }
            else
            {
                Debug.LogWarning($"[RenderDocCapture] {message}");
            }
        }
    }
}

