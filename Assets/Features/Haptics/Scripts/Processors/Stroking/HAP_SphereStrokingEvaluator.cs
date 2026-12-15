using System.Collections.Generic;
using UnityEngine;

#nullable enable

namespace Features.Haptics.Processors
{
    /// <summary>
    /// 球表面と手点群重心との距離評価モード。
    /// </summary>
    public enum SphereSurfaceDistanceMode
    {
        /// <summary>球表面からの符号なし距離 |d - R| を評価します。</summary>
        UnsignedSurfaceDistance,
        /// <summary>球の内部を距離 0 として扱う max(0, d - R) を評価します。</summary>
        IncludeInterior
    }

    /// <summary>
    /// 時分割焦点として採用するクラスタの抽出方式。
    /// </summary>
    public enum StrokingFocusSelectionMode
    {
        /// <summary>離散化された各球（ボーン相当）ごとに、最も近いクラスタ重心を1つだけ採用します（重複クラスタは除外）。</summary>
        PerSphereClosestCluster,
        /// <summary>いずれかの球表面条件を満たすすべてのクラスタ重心を採用します。</summary>
        AllMatchingClusters
    }

    /// <summary>
    /// 対象オブジェクト上の球群と、HCD_Pipeline で追跡中の手点群重心 (Centroid) との
    /// 表面距離判定を担当する純粋計算クラス。
    /// </summary>
    public static class HAP_SphereStrokingEvaluator
    {
        /// <summary>
        /// 球表面と点群重心との距離（メートル）を計算します。
        /// </summary>
        public static float CalculateSurfaceDistance(
            Vector3 sphereCenter,
            Vector3 clusterCentroid,
            float sphereRadius,
            SphereSurfaceDistanceMode distanceMode)
        {
            float centerDistance = Vector3.Distance(sphereCenter, clusterCentroid);
            if (distanceMode == SphereSurfaceDistanceMode.IncludeInterior)
            {
                return Mathf.Max(0f, centerDistance - sphereRadius);
            }
            return Mathf.Abs(centerDistance - sphereRadius);
        }

        /// <summary>
        /// いずれかの球表面に対してしきい値以内にある有効クラスタが 1 つ以上存在するかを判定します。
        /// </summary>
        public static bool HasAnyActiveCluster(
            IReadOnlyList<TrackedCluster>? clusters,
            IReadOnlyList<Vector3> sphereCenters,
            float sphereRadius,
            float surfaceDistanceThreshold,
            SphereSurfaceDistanceMode distanceMode)
        {
            if (clusters == null || clusters.Count == 0 || sphereCenters.Count == 0) return false;

            for (int i = 0; i < clusters.Count; i++)
            {
                TrackedCluster cluster = clusters[i];
                if (!cluster.IsAlive) continue;

                for (int j = 0; j < sphereCenters.Count; j++)
                {
                    float surfDist = CalculateSurfaceDistance(sphereCenters[j], cluster.Centroid, sphereRadius, distanceMode);
                    if (surfDist <= surfaceDistanceThreshold)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private struct ClusterCandidate
        {
            public TrackedCluster Cluster;
            public float SurfaceDistance;
        }

        private static readonly List<ClusterCandidate> _candidateBuffer = new List<ClusterCandidate>(64);

        /// <summary>
        /// 抽出方式に基づき、しきい値以内の球表面に対応する有効クラスタを重複なく収集します。
        /// 候補数が <paramref name="maxFocusCount"/> を超える場合は、球表面距離が近い順に上位のみを採用します。
        /// </summary>
        public static void CollectActiveClusters(
            IReadOnlyList<TrackedCluster>? clusters,
            IReadOnlyList<Vector3> sphereCenters,
            float sphereRadius,
            float surfaceDistanceThreshold,
            SphereSurfaceDistanceMode distanceMode,
            List<TrackedCluster> outActiveClusters,
            StrokingFocusSelectionMode selectionMode = StrokingFocusSelectionMode.PerSphereClosestCluster,
            int maxFocusCount = 4)
        {
            outActiveClusters.Clear();
            _candidateBuffer.Clear();
            if (clusters == null || clusters.Count == 0 || sphereCenters.Count == 0 || maxFocusCount <= 0) return;

            if (selectionMode == StrokingFocusSelectionMode.PerSphereClosestCluster)
            {
                for (int j = 0; j < sphereCenters.Count; j++)
                {
                    Vector3 center = sphereCenters[j];
                    int bestIdx = -1;
                    float bestSurfDist = float.MaxValue;

                    for (int i = 0; i < clusters.Count; i++)
                    {
                        TrackedCluster cluster = clusters[i];
                        if (!cluster.IsAlive) continue;

                        float surfDist = CalculateSurfaceDistance(center, cluster.Centroid, sphereRadius, distanceMode);
                        if (surfDist <= surfaceDistanceThreshold && surfDist < bestSurfDist)
                        {
                            bestSurfDist = surfDist;
                            bestIdx = i;
                        }
                    }

                    if (bestIdx >= 0)
                    {
                        TrackedCluster matched = clusters[bestIdx];
                        AddOrUpdateCandidate(matched, bestSurfDist);
                    }
                }
            }
            else
            {
                for (int i = 0; i < clusters.Count; i++)
                {
                    TrackedCluster cluster = clusters[i];
                    if (!cluster.IsAlive) continue;

                    float minSurfDist = float.MaxValue;
                    bool hit = false;
                    for (int j = 0; j < sphereCenters.Count; j++)
                    {
                        float surfDist = CalculateSurfaceDistance(sphereCenters[j], cluster.Centroid, sphereRadius, distanceMode);
                        if (surfDist <= surfaceDistanceThreshold && surfDist < minSurfDist)
                        {
                            minSurfDist = surfDist;
                            hit = true;
                        }
                    }

                    if (hit)
                    {
                        AddOrUpdateCandidate(cluster, minSurfDist);
                    }
                }
            }

            if (_candidateBuffer.Count > maxFocusCount)
            {
                _candidateBuffer.Sort((a, b) => a.SurfaceDistance.CompareTo(b.SurfaceDistance));
            }

            int count = Mathf.Min(_candidateBuffer.Count, maxFocusCount);
            for (int i = 0; i < count; i++)
            {
                outActiveClusters.Add(_candidateBuffer[i].Cluster);
            }
        }

        private static void AddOrUpdateCandidate(TrackedCluster cluster, float surfaceDistance)
        {
            for (int k = 0; k < _candidateBuffer.Count; k++)
            {
                if (_candidateBuffer[k].Cluster.Id == cluster.Id)
                {
                    if (surfaceDistance < _candidateBuffer[k].SurfaceDistance)
                    {
                        _candidateBuffer[k] = new ClusterCandidate
                        {
                            Cluster = cluster,
                            SurfaceDistance = surfaceDistance
                        };
                    }
                    return;
                }
            }

            _candidateBuffer.Add(new ClusterCandidate
            {
                Cluster = cluster,
                SurfaceDistance = surfaceDistance
            });
        }

        /// <summary>
        /// 指定した球に対して最も表面距離が近い有効クラスタ重心と表面距離を取得します。
        /// </summary>
        public static bool TryGetClosestClusterToSphere(
            IReadOnlyList<TrackedCluster>? clusters,
            Vector3 sphereCenter,
            float sphereRadius,
            SphereSurfaceDistanceMode distanceMode,
            out Vector3 closestCentroid,
            out float closestSurfaceDistance)
        {
            closestCentroid = Vector3.zero;
            closestSurfaceDistance = float.MaxValue;
            if (clusters == null || clusters.Count == 0) return false;

            bool found = false;
            for (int i = 0; i < clusters.Count; i++)
            {
                TrackedCluster cluster = clusters[i];
                if (!cluster.IsAlive) continue;

                float surfDist = CalculateSurfaceDistance(sphereCenter, cluster.Centroid, sphereRadius, distanceMode);
                if (!found || surfDist < closestSurfaceDistance)
                {
                    closestSurfaceDistance = surfDist;
                    closestCentroid = cluster.Centroid;
                    found = true;
                }
            }

            return found;
        }
    }
}

