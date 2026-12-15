using System.Collections.Generic;
using UnityEngine;
using Features.Haptics.Processors;

#nullable enable

namespace Features.Haptics.Debug
{
    /// <summary>
    /// 撫で動作（Stroking）用コントローラーの球群、しきい値シェル、
    /// および点群重心への焦点形成状態を Scene ビューに可視化するヘルパークラス。
    /// </summary>
    public static class HAP_StrokingGizmoDrawer
    {
        /// <summary>
        /// 球表面判定および焦点形成位置の Gizmo を描画します。
        /// </summary>
        public static void Draw(
            HAP_BaseObjectHapticsController controller,
            IReadOnlyList<Vector3> sphereCenters,
            float sphereRadius,
            float surfaceDistanceThreshold,
            SphereSurfaceDistanceMode distanceMode,
            bool drawThresholdShell)
        {
            if (controller == null || !HAP_ObjectGizmoDrawer.ShouldDrawGizmos(controller)) return;

            IReadOnlyList<TrackedCluster>? clusters = HAP_TargetContactEvaluator.GetTrackedClusters(controller);

            if (controller.drawAliveClusterGizmos && clusters != null)
            {
                DrawAliveCentroids(clusters);
            }

            for (int i = 0; i < sphereCenters.Count; i++)
            {
                Vector3 center = sphereCenters[i];
                bool hasClosest = HAP_SphereStrokingEvaluator.TryGetClosestClusterToSphere(
                    clusters, center, sphereRadius, distanceMode,
                    out Vector3 closestCentroid, out float closestSurfDist);

                bool isSphereActive = hasClosest && closestSurfDist <= surfaceDistanceThreshold;
                Color sphereColor = isSphereActive ? controller.activeColor : controller.inactiveColor;

                Gizmos.color = sphereColor;
                Gizmos.DrawWireSphere(center, sphereRadius);
                Gizmos.DrawSphere(center, Mathf.Min(0.0025f, sphereRadius * 0.25f));

                if (drawThresholdShell)
                {
                    Gizmos.color = new Color(sphereColor.r, sphereColor.g, sphereColor.b, 0.35f);
                    Gizmos.DrawWireSphere(center, sphereRadius + surfaceDistanceThreshold);
                }

                if (isSphereActive)
                {
                    Gizmos.color = Color.yellow;
                    Gizmos.DrawLine(center, closestCentroid);
                    Gizmos.DrawSphere(closestCentroid, 0.004f);
                }
            }
        }

        private static void DrawAliveCentroids(IReadOnlyList<TrackedCluster> clusters)
        {
            for (int i = 0; i < clusters.Count; i++)
            {
                TrackedCluster c = clusters[i];
                if (!c.IsAlive) continue;

                Gizmos.color = new Color(0f, 0.9f, 1f, 0.9f);
                Gizmos.DrawWireSphere(c.Centroid, 0.006f);
                Gizmos.DrawSphere(c.Centroid, 0.0025f);
            }
        }
    }
}

