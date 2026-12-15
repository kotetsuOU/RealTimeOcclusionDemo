using System.Collections.Generic;
using UnityEngine;
using Features.HapticsCollision.Core;

#nullable enable

namespace Features.Haptics.Processors
{
    /// <summary>
    /// オブジェクト触覚ターゲット（部位）のアクティブ判定（空中判定・手との近接接触判定）を担当する評価クラス。
    /// コントローラー本体から判定ロジックを分離し、Pure C# 的な責務として集約しています。
    /// </summary>
    public static class HAP_TargetContactEvaluator
    {
        /// <summary>
        /// 指定されたターゲット情報が現在ハプティクス照射可能なアクティブ状態であるかどうかを判定します。
        /// </summary>
        public static bool IsTargetActive(
            HAP_BaseObjectHapticsController controller,
            HapticsTargetInfo info)
        {
            if (controller == null || info.Transform == null) return false;
            if (!info.IsEnabled) return false;

            Vector3 pos = info.Transform.position + info.Offset;
            float threshold = info.HandContactThreshold > 0f ? info.HandContactThreshold : controller.handContactThreshold;
            return EvaluatePositionActive(controller, info.Transform, pos, info.ShouldApplyAirborneCheck, threshold);
        }

        /// <summary>
        /// 事前に取得済みのクラスタ一覧および Precision モード設定を用いてターゲットのアクティブ状態を判定します（ホットパス用）。
        /// </summary>
        public static bool IsTargetActive(
            HAP_BaseObjectHapticsController controller,
            HapticsTargetInfo info,
            IReadOnlyList<TrackedCluster>? cachedClusters,
            bool includePrecision)
        {
            if (controller == null || info.Transform == null) return false;
            if (!info.IsEnabled) return false;

            Vector3 pos = info.Transform.position + info.Offset;
            float threshold = info.HandContactThreshold > 0f ? info.HandContactThreshold : controller.handContactThreshold;
            if (!IsGrounded(controller, info.Transform, pos, info.ShouldApplyAirborneCheck))
            {
                return false;
            }

            if (controller.onlyTargetHandContact)
            {
                if (!TryGetClosestClusterContact(cachedClusters, pos, out _, out float closestDistance, includePrecision) ||
                    closestDistance > threshold)
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// 指定されたコントローラーが参照する HCD_Pipeline で Precision モードが有効かどうかを返します。
        /// </summary>
        public static bool ShouldCheckPrecision(HAP_BaseObjectHapticsController controller)
        {
            if (controller == null) return true;
            HCD_Pipeline? pipeline = ResolvePipeline(controller);
            return pipeline == null || pipeline.clusteringProcessor == null || pipeline.clusteringProcessor.precisionMode;
        }

        /// <summary>
        /// 指定されたターゲットが現在ハプティクス照射可能なアクティブ状態であるかどうかを判定します。
        /// </summary>
        public static bool IsTargetActive(
            HAP_BaseObjectHapticsController controller,
            Transform? targetTransform,
            bool isEnabled,
            bool isTail,
            float customContactThreshold = -1f,
            bool? applyAirborneCheck = null)
        {
            if (controller == null || targetTransform == null) return false;
            if (!isEnabled) return false;

            bool shouldCheckAirborne = applyAirborneCheck ?? !isTail;
            float threshold = customContactThreshold > 0f ? customContactThreshold : controller.handContactThreshold;
            return EvaluatePositionActive(controller, targetTransform, targetTransform.position, shouldCheckAirborne, threshold);
        }

        /// <summary>
        /// 指定されたターゲットが接地しているか（または空中判定の対象外か）を判定します。
        /// </summary>
        public static bool IsGrounded(
            HAP_BaseObjectHapticsController controller,
            Transform? targetTransform,
            Vector3 worldPos,
            bool shouldCheckAirborne)
        {
            if (controller == null || !shouldCheckAirborne || !controller.disableWhenInAir) return true;

            Transform? effectiveRoot = GetEffectiveRootTransform(controller, targetTransform);
            if (effectiveRoot == null) return true;

            float relHeight = worldPos.y - effectiveRoot.position.y;
            return relHeight <= controller.airborneHeightThreshold;
        }

        /// <summary>
        /// コントローラーに紐づく HCD_Pipeline から追跡中クラスタ一覧を取得します。
        /// </summary>
        public static IReadOnlyList<TrackedCluster>? GetTrackedClusters(HAP_BaseObjectHapticsController controller)
        {
            if (controller == null) return null;
            HCD_Pipeline? pipeline = ResolvePipeline(controller);
            return pipeline != null ? pipeline.GetTrackedClusters() : null;
        }

        /// <summary>
        /// HCD_Pipeline で追跡中のクラスタ群から、指定座標に最も近い接触代表点と距離を取得します。
        /// 重心 (Centroid) だけでなく RawPointPosition / MeshSurfacePosition / Precision サンプル点 (rp00..rp15) も評価します。
        /// </summary>
        public static bool TryGetClosestClusterContact(
            HAP_BaseObjectHapticsController controller,
            Vector3 targetPos,
            out Vector3 closestPoint,
            out float closestDistance)
        {
            var clusters = GetTrackedClusters(controller);
            return TryGetClosestClusterContact(clusters, targetPos, out closestPoint, out closestDistance);
        }

        /// <summary>
        /// クラスタリストから、指定座標に最も近い接触代表点と距離を取得します。
        /// </summary>
        public static bool TryGetClosestClusterContact(
            IReadOnlyList<TrackedCluster>? clusters,
            Vector3 targetPos,
            out Vector3 closestPoint,
            out float closestDistance,
            bool includePrecision = true)
        {
            closestPoint = Vector3.zero;
            closestDistance = float.MaxValue;
            if (clusters == null || clusters.Count == 0) return false;

            float bestSqrDist = float.MaxValue;
            bool found = false;

            for (int i = 0; i < clusters.Count; i++)
            {
                var c = clusters[i];
                if (!c.IsAlive) continue;

                UpdateClosestCandidate(c.Centroid, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: true);
                UpdateClosestCandidate(c.RawPointPosition, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                UpdateClosestCandidate(c.MeshSurfacePosition, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);

                if (includePrecision)
                {
                    var p = c.Precision;
                    UpdateClosestCandidate(p.rp00, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp01, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp02, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp03, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp04, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp05, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp06, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp07, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp08, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp09, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp10, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp11, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp12, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp13, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp14, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                    UpdateClosestCandidate(p.rp15, targetPos, ref closestPoint, ref bestSqrDist, ref found, allowZero: false);
                }
            }

            if (found)
            {
                closestDistance = Mathf.Sqrt(bestSqrDist);
            }

            return found;
        }

        private static bool EvaluatePositionActive(
            HAP_BaseObjectHapticsController controller,
            Transform targetTransform,
            Vector3 pos,
            bool shouldCheckAirborne,
            float threshold)
        {
            if (!IsGrounded(controller, targetTransform, pos, shouldCheckAirborne))
            {
                return false;
            }

            if (controller.onlyTargetHandContact)
            {
                HCD_Pipeline? pipeline = ResolvePipeline(controller);
                IReadOnlyList<TrackedCluster>? clusters = pipeline != null ? pipeline.GetTrackedClusters() : null;
                bool includePrecision = pipeline == null || pipeline.clusteringProcessor == null || pipeline.clusteringProcessor.precisionMode;
                if (!TryGetClosestClusterContact(clusters, pos, out _, out float closestDistance, includePrecision) ||
                    closestDistance > threshold)
                {
                    return false;
                }
            }

            return true;
        }

        private static HCD_Pipeline? ResolvePipeline(HAP_BaseObjectHapticsController controller)
        {
            HCD_Pipeline? pipeline = (controller.autdController != null) ? controller.autdController.hcdPipeline : null;
            if (pipeline == null)
            {
                pipeline = HCD_Pipeline.Instance ?? Object.FindAnyObjectByType<HCD_Pipeline>();
            }
            return pipeline;
        }

        private static void UpdateClosestCandidate(
            Vector3 candidate,
            Vector3 targetPos,
            ref Vector3 bestPoint,
            ref float bestSqrDist,
            ref bool found,
            bool allowZero)
        {
            if (!allowZero && candidate.sqrMagnitude < 1e-8f) return;

            float sqrDist = (candidate - targetPos).sqrMagnitude;
            if (sqrDist < bestSqrDist)
            {
                bestSqrDist = sqrDist;
                bestPoint = candidate;
                found = true;
            }
        }

        /// <summary>
        /// 接地判定（空中判定）の基準となる有効なキャラクターのルートTransformを取得します。
        /// </summary>
        public static Transform? GetEffectiveRootTransform(
            HAP_BaseObjectHapticsController controller,
            Transform? fallbackTarget = null)
        {
            if (controller == null) return fallbackTarget;

            if (controller.rootTransform != null &&
                controller.rootTransform != controller.transform &&
                controller.rootTransform.gameObject.activeInHierarchy)
            {
                return controller.rootTransform;
            }

            // fallbackTarget から親方向へモデルのルート（Animator または SkinnedMeshRenderer を持つ階層）を探索
            if (fallbackTarget != null && fallbackTarget.gameObject.activeInHierarchy)
            {
                var animator = fallbackTarget.GetComponentInParent<Animator>();
                if (animator != null && animator.gameObject.activeInHierarchy)
                {
                    controller.rootTransform = animator.transform;
                    return controller.rootTransform;
                }
                var smr = fallbackTarget.GetComponentInParent<SkinnedMeshRenderer>();
                if (smr != null && smr.gameObject.activeInHierarchy)
                {
                    controller.rootTransform = smr.transform;
                    return controller.rootTransform;
                }
                if (fallbackTarget.root != null &&
                    fallbackTarget.root != controller.transform.root &&
                    fallbackTarget.root.gameObject.activeInHierarchy)
                {
                    controller.rootTransform = fallbackTarget.root;
                    return controller.rootTransform;
                }
            }

            return controller.rootTransform != null ? controller.rootTransform : controller.transform;
        }
    }
}
