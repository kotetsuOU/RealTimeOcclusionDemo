using UnityEngine;

namespace RealTimeOcclusion.DebugTools
{
    /// <summary>
    /// Spec 計測モード（案 A: Editor 一時停止 / 案 B: Standalone Spec ビルド）実行時に
    /// 無効化する補助カメラ・デバッグオブジェクトの条件を保持する設定アセットです。
    /// </summary>
    [CreateAssetMenu(
        fileName = "SpecProfilingSettings",
        menuName = "Tools/Debug/Spec Profiling Settings")]
    public sealed class SpecProfilingSettings : ScriptableObject
    {
        /// <summary>
        /// <see cref="Resources.Load{T}(string)"/> で参照するリソースパスです。
        /// </summary>
        public const string ResourcesLoadPath = "SpecProfilingSettings";

        /// <summary>
        /// プロジェクト内の既定アセット保存パスです。
        /// </summary>
        public const string DefaultAssetPath = "Assets/Resources/SpecProfilingSettings.asset";

        private static SpecProfilingSettings _fallbackInstance;

        [Header("Standalone Build Behavior")]
        [Tooltip("Standalone ビルド起動時に、Spec 計測用のミュート設定を自動適用します。")]
        public bool enableInStandaloneBuild = true;

        [Tooltip("ON の場合、コマンドライン引数 -spec-mode が渡されたときのみ Standalone ビルドでミュートを適用します。")]
        public bool requireSpecArgInStandaloneBuild = false;

        [Header("Camera & Debug Root Filtering")]
        [Tooltip("名前に SICESI または OPE を含む補助・評価用 Camera を自動無効化します。")]
        public bool disableEvaluationCameras = true;

        [Tooltip("シーン内の DebugOnly ルート GameObject を丸ごと非アクティブ化します（必要なデバッグ入力まで止める場合は OFF 推奨）。")]
        public bool disableDebugOnlyRoot = false;

        [Tooltip("計測中に Debug.unityLogger.logEnabled を OFF にします。")]
        public bool muteUnityLoggerDuringSpec = false;

        [Header("Target Names (Exact Match)")]
        [Tooltip("Spec 計測時に非アクティブ化する GameObject 名の一覧です。")]
        public string[] disabledGameObjectNames = new[]
        {
            "SICESISceneCameraAdditional",
            "SICESISceneCamera",
            "PointCloudViewerController",
            "PCV_Analysis",
            "OccupancyPatternExperiment"
        };

        [Tooltip("Spec 計測時にコンポーネント単位で無効化する Behaviour 型名の一覧です。")]
        public string[] disabledBehaviourTypeNames = new[]
        {
            "HCD_DebugVisualizer"
        };

        /// <summary>
        /// Resources 上の設定アセットを読み込み、未作成の場合はメモリ上の既定インスタンスを返します。
        /// </summary>
        public static SpecProfilingSettings LoadOrCreateDefault()
        {
            SpecProfilingSettings loaded = Resources.Load<SpecProfilingSettings>(ResourcesLoadPath);
            if (loaded != null)
            {
                return loaded;
            }

            if (_fallbackInstance == null)
            {
                _fallbackInstance = CreateInstance<SpecProfilingSettings>();
                _fallbackInstance.hideFlags = HideFlags.HideAndDontSave;
            }

            return _fallbackInstance;
        }
    }
}

