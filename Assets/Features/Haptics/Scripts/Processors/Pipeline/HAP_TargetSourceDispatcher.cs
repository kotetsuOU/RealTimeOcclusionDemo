#nullable enable
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Features.Haptics.Processors
{
    /// <summary>
    /// HapticsSourceMode に応じて触覚刺激のターゲットデータ（HCD接触クラスタ / CustomControllerターゲット）を抽出・収集し、
    /// オブジェクトコントローラーの排他切り替えを管理する専任ディスパッチャー。
    /// </summary>
    public class HAP_TargetSourceDispatcher
    {
        private readonly List<TrackedCluster> _activeClustersBuffer = new List<TrackedCluster>();
        private readonly List<HAP_FociGenerator.ClusterFociData> _objectFociBuffer = new List<HAP_FociGenerator.ClusterFociData>();

        /// <summary>
        /// 現在のモードおよび設定に基づいて触覚ターゲットを収集します。
        /// </summary>
        /// <returns>有効な照射ターゲットが存在する場合は true</returns>
        public bool CollectTargets(
            HapticsSourceMode sourceMode,
            bool bypassHaptics,
            HCD_Pipeline? hcdPipeline,
            List<HAP_BaseObjectHapticsController> objectControllers,
            int activeControllerIndex,
            float focusIntensityPascal,
            Vector3 offset,
            out List<TrackedCluster> activeClusters,
            out List<HAP_FociGenerator.ClusterFociData> objectFociList)
        {
            _activeClustersBuffer.Clear();
            _objectFociBuffer.Clear();
            activeClusters = _activeClustersBuffer;
            objectFociList = _objectFociBuffer;

            // バイパス時または Manual モード時はターゲットなしとして扱う
            if (bypassHaptics || sourceMode == HapticsSourceMode.Manual)
            {
                return false;
            }

            if (sourceMode == HapticsSourceMode.ObjectTarget)
            {
                RemoveNullControllers(objectControllers);
                if (objectControllers.Count > 0)
                {
                    int validIdx = Mathf.Clamp(activeControllerIndex, 0, objectControllers.Count - 1);
                    var activeCtrl = objectControllers[validIdx];
                    if (activeCtrl != null && activeCtrl.enabled && !activeCtrl.experimentStimulusSuppressed && activeCtrl.HasActiveTargets())
                    {
                        var foci = activeCtrl.GetHapticsTargets(focusIntensityPascal, offset);
                        for (int i = 0; i < foci.Count; i++)
                        {
                            _objectFociBuffer.Add(foci[i]);
                        }
                    }
                }
                return _objectFociBuffer.Count > 0;
            }
            else if (sourceMode == HapticsSourceMode.AutoHCD)
            {
                if (hcdPipeline != null)
                {
                    var trackedClusters = hcdPipeline.GetTrackedClusters();
                    for (int i = 0; i < trackedClusters.Count; i++)
                    {
                        TrackedCluster c = trackedClusters[i];
                        if (c.IsAlive && c.Force > 0.01f)
                        {
                            _activeClustersBuffer.Add(c);
                        }
                    }
                    return _activeClustersBuffer.Count > 0;
                }
            }

            return false;
        }

        /// <summary>
        /// 指定されたインデックスのコントローラーのみを有効化し、他を非アクティブへ同期切り替えします。
        /// </summary>
        public void SynchronizeActiveController(List<HAP_BaseObjectHapticsController> controllers, ref int activeIndex, GameObject owner)
        {
            RemoveNullControllers(controllers);
            if (controllers.Count == 0)
            {
                activeIndex = 0;
                return;
            }

            activeIndex = Mathf.Clamp(activeIndex, 0, controllers.Count - 1);

            for (int i = 0; i < controllers.Count; i++)
            {
                var ctrl = controllers[i];
                if (ctrl != null)
                {
                    bool isActive = (i == activeIndex);
                    ctrl.enabled = isActive;

                    // 自身とは別の GameObject にアタッチされている場合、GameObject 自体の SetActive も同期
                    if (ctrl.gameObject != owner)
                    {
                        ctrl.gameObject.SetActive(isActive);
                    }
                }
            }
        }

        private static void RemoveNullControllers(List<HAP_BaseObjectHapticsController> controllers)
        {
            for (int i = controllers.Count - 1; i >= 0; i--)
            {
                if (controllers[i] == null)
                {
                    controllers.RemoveAt(i);
                }
            }
        }
    }
}
