using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealTimeOcclusion.DebugTools
{
    /// <summary>
    /// Spec 計測モード（案 A: Editor 一時停止 / 案 B: Standalone Spec ビルド）において、
    /// シーン内の補助カメラやデバッグ用オブジェクトを一時的に停止・復元するランタイム制御クラスです。
    /// </summary>
    public static class SpecProfilingRuntimeGate
    {
        /// <summary>
        /// Standalone ビルドで Spec 計測ミュートを強制有効化するコマンドライン引数です。
        /// </summary>
        public const string ForceEnableArg = "-spec-mode";

        /// <summary>
        /// Standalone ビルドで Spec 計測ミュートを強制無効化するコマンドライン引数です。
        /// </summary>
        public const string ForceDisableArg = "-no-spec-mode";

        private struct CameraState
        {
            public Camera Target;
            public bool WasEnabled;
        }

        private struct GameObjectState
        {
            public GameObject Target;
            public bool WasActive;
        }

        private struct BehaviourState
        {
            public Behaviour Target;
            public bool WasEnabled;
        }

        private static readonly List<CameraState> _savedCameras = new List<CameraState>();
        private static readonly List<GameObjectState> _savedGameObjects = new List<GameObjectState>();
        private static readonly List<BehaviourState> _savedBehaviours = new List<BehaviourState>();
        private static readonly List<string> _mutedDescriptions = new List<string>();

        private static bool _savedLoggerEnabled = true;
        private static bool _didModifyLogger;

        /// <summary>
        /// 現在ランタイム側の Spec ミュートが適用中かどうかを返します。
        /// </summary>
        public static bool IsActive { get; private set; }

        /// <summary>
        /// 直近の <see cref="Apply"/> で停止した項目の一覧を返します。
        /// </summary>
        public static IReadOnlyList<string> MutedDescriptions => _mutedDescriptions;

        /// <summary>
        /// 指定した設定に基づいて補助カメラ・デバッグオブジェクト・ログを停止します。
        /// </summary>
        public static int Apply(SpecProfilingSettings settings)
        {
            if (IsActive)
            {
                Restore();
            }

            if (settings == null)
            {
                settings = SpecProfilingSettings.LoadOrCreateDefault();
            }

            _mutedDescriptions.Clear();

            if (settings.disableEvaluationCameras)
            {
                MuteEvaluationCameras();
            }

            if (settings.disableDebugOnlyRoot)
            {
                MuteGameObjectByExactName("DebugOnly");
            }

            if (settings.disabledGameObjectNames != null)
            {
                for (int i = 0; i < settings.disabledGameObjectNames.Length; i++)
                {
                    string targetName = settings.disabledGameObjectNames[i];
                    if (!string.IsNullOrWhiteSpace(targetName))
                    {
                        MuteGameObjectByExactName(targetName);
                    }
                }
            }

            if (settings.disabledBehaviourTypeNames != null && settings.disabledBehaviourTypeNames.Length > 0)
            {
                MuteBehavioursByTypeNames(settings.disabledBehaviourTypeNames);
            }

            if (settings.muteUnityLoggerDuringSpec && Debug.unityLogger.logEnabled)
            {
                _savedLoggerEnabled = Debug.unityLogger.logEnabled;
                Debug.unityLogger.logEnabled = false;
                _didModifyLogger = true;
                _mutedDescriptions.Add("[Logger] Debug.unityLogger.logEnabled = false");
            }

            IsActive = true;
            return _mutedDescriptions.Count;
        }

        /// <summary>
        /// <see cref="Apply"/> によって停止したオブジェクト・カメラ・ログ設定を元の状態へ復元します。
        /// </summary>
        public static void Restore()
        {
            if (!IsActive)
            {
                return;
            }

            if (_didModifyLogger)
            {
                Debug.unityLogger.logEnabled = _savedLoggerEnabled;
                _didModifyLogger = false;
            }

            for (int i = _savedBehaviours.Count - 1; i >= 0; i--)
            {
                BehaviourState state = _savedBehaviours[i];
                if (state.Target != null)
                {
                    state.Target.enabled = state.WasEnabled;
                }
            }

            for (int i = _savedGameObjects.Count - 1; i >= 0; i--)
            {
                GameObjectState state = _savedGameObjects[i];
                if (state.Target != null)
                {
                    state.Target.SetActive(state.WasActive);
                }
            }

            for (int i = _savedCameras.Count - 1; i >= 0; i--)
            {
                CameraState state = _savedCameras[i];
                if (state.Target != null)
                {
                    state.Target.enabled = state.WasEnabled;
                }
            }

            _savedBehaviours.Clear();
            _savedGameObjects.Clear();
            _savedCameras.Clear();
            _mutedDescriptions.Clear();
            IsActive = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void OnAfterSceneLoad()
        {
            // Editor 上では EditorSpecProfilingController が制御するため自動適用しない
            if (Application.isEditor)
            {
                return;
            }

            bool hasForceEnable = false;
            bool hasForceDisable = false;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, ForceDisableArg, StringComparison.OrdinalIgnoreCase))
                {
                    hasForceDisable = true;
                }
                else if (string.Equals(arg, ForceEnableArg, StringComparison.OrdinalIgnoreCase))
                {
                    hasForceEnable = true;
                }
            }

            if (hasForceDisable)
            {
                return;
            }

            SpecProfilingSettings settings = SpecProfilingSettings.LoadOrCreateDefault();
            bool shouldApply = hasForceEnable || (settings.enableInStandaloneBuild && !settings.requireSpecArgInStandaloneBuild);
            if (!shouldApply)
            {
                return;
            }

            int count = Apply(settings);
            if (Debug.unityLogger.logEnabled)
            {
                Debug.Log($"[SpecProfiling] Standalone Spec Mode applied ({count} items muted).");
            }
        }

        private static void MuteEvaluationCameras()
        {
            Camera[] cameras = UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include);

            for (int i = 0; i < cameras.Length; i++)
            {
                Camera cam = cameras[i];
                if (cam == null || !cam.enabled || !cam.gameObject.scene.IsValid())
                {
                    continue;
                }

                string camName = cam.name;
                bool isEvaluationCamera =
                    camName.IndexOf("SICESI", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    camName.IndexOf("OPE", StringComparison.OrdinalIgnoreCase) >= 0;

                if (!isEvaluationCamera || ContainsCamera(cam))
                {
                    continue;
                }

                _savedCameras.Add(new CameraState
                {
                    Target = cam,
                    WasEnabled = cam.enabled
                });
                cam.enabled = false;
                _mutedDescriptions.Add($"[Camera] {camName}");
            }
        }

        private static void MuteGameObjectByExactName(string targetName)
        {
            Transform[] transforms = UnityEngine.Object.FindObjectsByType<Transform>(FindObjectsInactive.Include);

            for (int i = 0; i < transforms.Length; i++)
            {
                Transform tr = transforms[i];
                if (tr == null)
                {
                    continue;
                }

                GameObject go = tr.gameObject;
                if (!go.scene.IsValid() || !go.activeSelf || !string.Equals(go.name, targetName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (ContainsGameObject(go))
                {
                    continue;
                }

                _savedGameObjects.Add(new GameObjectState
                {
                    Target = go,
                    WasActive = true
                });
                go.SetActive(false);
                _mutedDescriptions.Add($"[GameObject] {go.name}");
            }
        }

        private static void MuteBehavioursByTypeNames(string[] typeNames)
        {
            Behaviour[] behaviours = UnityEngine.Object.FindObjectsByType<Behaviour>(FindObjectsInactive.Include);

            for (int i = 0; i < behaviours.Length; i++)
            {
                Behaviour behaviour = behaviours[i];
                if (behaviour == null || !behaviour.enabled || !behaviour.gameObject.scene.IsValid())
                {
                    continue;
                }

                string typeName = behaviour.GetType().Name;
                bool matched = false;
                for (int j = 0; j < typeNames.Length; j++)
                {
                    if (!string.IsNullOrWhiteSpace(typeNames[j]) &&
                        string.Equals(typeName, typeNames[j], StringComparison.Ordinal))
                    {
                        matched = true;
                        break;
                    }
                }

                if (!matched || ContainsBehaviour(behaviour))
                {
                    continue;
                }

                _savedBehaviours.Add(new BehaviourState
                {
                    Target = behaviour,
                    WasEnabled = true
                });
                behaviour.enabled = false;
                _mutedDescriptions.Add($"[Behaviour] {typeName} ({behaviour.gameObject.name})");
            }
        }

        private static bool ContainsCamera(Camera target)
        {
            for (int i = 0; i < _savedCameras.Count; i++)
            {
                if (_savedCameras[i].Target == target)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsGameObject(GameObject target)
        {
            for (int i = 0; i < _savedGameObjects.Count; i++)
            {
                if (_savedGameObjects[i].Target == target)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool ContainsBehaviour(Behaviour target)
        {
            for (int i = 0; i < _savedBehaviours.Count; i++)
            {
                if (_savedBehaviours[i].Target == target)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

