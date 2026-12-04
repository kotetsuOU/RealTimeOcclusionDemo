using System.Collections.Generic;
using UnityEngine;
using Features.Haptics.Processors;

#nullable enable

namespace Features.Haptics.Debug
{
    /// <summary>
    /// HAP_BaseObjectHapticsController 派生クラスのターゲット部位、接地判定線、手との接触判定球などの
    /// Sceneビュー Gizmo 描画処理を担当するヘルパークラス。
    /// コントローラー本体から Gizmo 描画の肥大化したコードを分離します。
    /// </summary>
    public static class HAP_ObjectGizmoDrawer
    {
        /// <summary>
        /// 指定されたオブジェクト触覚コントローラーの全ターゲット Gizmo を描画します。
        /// </summary>
        public static void Draw(HAP_BaseObjectHapticsController controller)
        {
            if (controller == null || !ShouldDrawGizmos(controller)) return;

            IReadOnlyList<TrackedCluster>? clusters =
                (controller.onlyTargetHandContact || controller.drawAliveClusterGizmos)
                    ? HAP_TargetContactEvaluator.GetTrackedClusters(controller)
                    : null;

            if (controller.drawAliveClusterGizmos && clusters != null)
            {
                DrawAliveClusterGizmos(clusters);
            }

            foreach (var info in controller.TargetInfos)
            {
                DrawTargetGizmo(controller, info, clusters);
            }
        }

        private static void DrawAliveClusterGizmos(IReadOnlyList<TrackedCluster> clusters)
        {
            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (!c.IsAlive) continue;

                Gizmos.color = new Color(0f, 0.9f, 1f, 0.9f);
                Gizmos.DrawWireSphere(c.Centroid, 0.008f);
                Gizmos.DrawSphere(c.Centroid, 0.003f);

                if ((c.RawPointPosition - c.Centroid).sqrMagnitude > 1e-6f)
                {
                    Gizmos.color = new Color(1f, 0.2f, 1f, 0.75f);
                    Gizmos.DrawWireSphere(c.RawPointPosition, 0.005f);
                    Gizmos.DrawLine(c.Centroid, c.RawPointPosition);
                }
            }
        }

        /// <summary>
        /// Gizmo描画を行うべき状態（drawGizmos, enabled, activeInHierarchy かつ sourceMode == ObjectTarget）であるかを判定します。
        /// </summary>
        public static bool ShouldDrawGizmos(HAP_BaseObjectHapticsController controller)
        {
            if (!controller.drawGizmos || !controller.enabled || !controller.gameObject.activeInHierarchy) return false;

            HAP_AUTDHapticsController? ctrl = controller.autdController;
#if UNITY_EDITOR
            if (ctrl == null)
            {
                ctrl = Object.FindAnyObjectByType<HAP_AUTDHapticsController>();
            }
#endif
            if (ctrl != null && ctrl.sourceMode != HapticsSourceMode.ObjectTarget)
            {
                return false;
            }

            return true;
        }

        private static void DrawTargetGizmo(
            HAP_BaseObjectHapticsController controller,
            HapticsTargetInfo info,
            IReadOnlyList<TrackedCluster>? clusters)
        {
            if (info.Transform == null) return;

            Vector3 pos = info.Transform.position + info.Offset;
            bool isEnabled = info.IsEnabled;
            float threshold = info.HandContactThreshold > 0f ? info.HandContactThreshold : controller.handContactThreshold;
            Transform? effectiveRoot = controller.GetEffectiveRootTransform(info.Transform);

            bool isGrounded = HAP_TargetContactEvaluator.IsGrounded(
                controller, info.Transform, pos, info.ShouldApplyAirborneCheck);

            bool hasClosestCluster = false;
            Vector3 closestPoint = Vector3.zero;
            float closestDist = float.MaxValue;
            if (controller.onlyTargetHandContact && clusters != null)
            {
                hasClosestCluster = HAP_TargetContactEvaluator.TryGetClosestClusterContact(
                    clusters, pos, out closestPoint, out closestDist);
            }

            bool hasHandContact = !controller.onlyTargetHandContact || (hasClosestCluster && closestDist <= threshold);
            bool active = isEnabled && isGrounded && hasHandContact;

            Color baseColor = isEnabled ? controller.activeColor : controller.inactiveColor;

            // 1. 接地判定（高さ判定）の可視化線を描画 (足など空中判定対象パーツのみ適用)
            if (info.ShouldApplyAirborneCheck && controller.disableWhenInAir && effectiveRoot != null)
            {
                Vector3 groundPt = new Vector3(pos.x, effectiveRoot.position.y, pos.z);
                Vector3 threshPt = new Vector3(pos.x, effectiveRoot.position.y + controller.airborneHeightThreshold, pos.z);

                Gizmos.color = baseColor;
                Gizmos.DrawLine(threshPt - Vector3.left * 0.01f, threshPt + Vector3.left * 0.01f);
                Gizmos.DrawLine(threshPt - Vector3.forward * 0.01f, threshPt + Vector3.forward * 0.01f);

                if (isGrounded)
                {
                    Gizmos.color = baseColor;
                    Gizmos.DrawLine(pos, groundPt);
                }
                else
                {
                    Gizmos.color = baseColor;
                    Gizmos.DrawLine(threshPt, groundPt);

                    Gizmos.color = Color.red;
                    Gizmos.DrawLine(pos, threshPt);
                }
            }

            // 2. 手の接触判定の可視化
            if (controller.onlyTargetHandContact)
            {
                if (!isEnabled)
                {
                    Gizmos.color = new Color(controller.inactiveColor.r, controller.inactiveColor.g, controller.inactiveColor.b, 0.2f);
                }
                else
                {
                    Gizmos.color = active ? new Color(0f, 1f, 0f, 0.45f) : new Color(1f, 0.9f, 0f, 0.35f);
                }
                Gizmos.DrawWireSphere(pos, threshold);

                if (isEnabled && hasClosestCluster)
                {
                    if (closestDist <= threshold)
                    {
                        Gizmos.color = controller.activeColor;
                        Gizmos.DrawLine(pos, closestPoint);
                        Gizmos.DrawWireSphere(closestPoint, 0.008f);
                    }
                    else if (closestDist <= Mathf.Max(threshold * 4f, 0.15f))
                    {
                        Gizmos.color = new Color(1f, 0.55f, 0f, 0.45f);
                        Gizmos.DrawLine(pos, closestPoint);
                        Gizmos.DrawWireSphere(closestPoint, 0.006f);
                    }
                }
            }

            // 3. 照射ターゲット位置の描画
            if (active)
            {
                Gizmos.color = controller.activeColor;
                Gizmos.DrawSphere(pos, 0.01f);
            }
            else
            {
                Gizmos.color = baseColor;
                Gizmos.DrawWireSphere(pos, 0.01f);
            }
        }
    }
}
