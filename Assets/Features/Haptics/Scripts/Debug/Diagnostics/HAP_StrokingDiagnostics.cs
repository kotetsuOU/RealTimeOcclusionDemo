using System.Collections.Generic;
using System.Text;
using UnityEngine;
using Core.Logging;
using Features.Haptics.Processors;

#nullable enable

namespace Features.Haptics.Debug
{
    /// <summary>
    /// 撫で動作（Stroking）コントローラー向けの診断レポート構築および出力ヘルパークラス。
    /// </summary>
    public static class HAP_StrokingDiagnostics
    {
        /// <summary>
        /// 現在の球配置・手点群重心との表面距離・焦点形成状態の診断テキストを構築して返します。
        /// </summary>
        public static string BuildReport(
            HAP_BaseObjectHapticsController controller,
            IReadOnlyList<Vector3> sphereCenters,
            float sphereRadius,
            float surfaceDistanceThreshold,
            SphereSurfaceDistanceMode distanceMode,
            StrokingFocusSelectionMode selectionMode = StrokingFocusSelectionMode.PerSphereClosestCluster,
            int maxFocusCount = 4)
        {
            if (controller == null) return "Controller is NULL";

            IReadOnlyList<TrackedCluster>? clusters = HAP_TargetContactEvaluator.GetTrackedClusters(controller);
            int totalClusters = clusters?.Count ?? 0;
            int aliveClusters = 0;
            if (clusters != null)
            {
                for (int i = 0; i < clusters.Count; i++)
                {
                    if (clusters[i].IsAlive) aliveClusters++;
                }
            }

            var activeClusters = new List<TrackedCluster>();
            HAP_SphereStrokingEvaluator.CollectActiveClusters(
                clusters, sphereCenters, sphereRadius, surfaceDistanceThreshold, distanceMode, activeClusters, selectionMode, maxFocusCount);

            var sb = new StringBuilder();
            sb.AppendLine($"[{controller.GetType().Name}] === Stroking 触覚診断レポート (Frame: {Time.frameCount}) ===");
            sb.AppendLine($"  [SphereConfig] Count={sphereCenters.Count}, Radius={sphereRadius * 1000f:F1}mm, SurfaceThreshold={surfaceDistanceThreshold * 1000f:F1}mm, Mode={distanceMode}");
            sb.AppendLine($"  [Clusters] Total={totalClusters}, Alive={aliveClusters}, ActiveFocusClusters={activeClusters.Count}");

            for (int i = 0; i < activeClusters.Count; i++)
            {
                TrackedCluster c = activeClusters[i];
                sb.AppendLine($"    -> Focus[{i}] ClusterID={c.Id}, Centroid={c.Centroid:F3}");
            }

            for (int i = 0; i < sphereCenters.Count; i++)
            {
                Vector3 center = sphereCenters[i];
                if (HAP_SphereStrokingEvaluator.TryGetClosestClusterToSphere(
                    clusters, center, sphereRadius, distanceMode,
                    out _, out float closestSurfDist))
                {
                    bool hit = closestSurfDist <= surfaceDistanceThreshold;
                    sb.AppendLine($"    - Sphere[{i}] Center={center:F3}, ClosestSurfDist={closestSurfDist * 1000f:F1}mm [{(hit ? "HIT" : "OUT")}]");
                }
                else
                {
                    sb.AppendLine($"    - Sphere[{i}] Center={center:F3}, ClosestSurfDist=N/A");
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// 診断レポートを構築し、AppLogger 経由で出力します。
        /// </summary>
        public static void LogDiagnostics(
            HAP_BaseObjectHapticsController controller,
            IReadOnlyList<Vector3> sphereCenters,
            float sphereRadius,
            float surfaceDistanceThreshold,
            SphereSurfaceDistanceMode distanceMode,
            StrokingFocusSelectionMode selectionMode = StrokingFocusSelectionMode.PerSphereClosestCluster,
            int maxFocusCount = 4)
        {
            if (controller == null) return;
            string report = BuildReport(controller, sphereCenters, sphereRadius, surfaceDistanceThreshold, distanceMode, selectionMode, maxFocusCount);
            AppLogger.Log(controller, HAP_LogTriggers.TagObjectHaptics, report);
        }
    }
}

