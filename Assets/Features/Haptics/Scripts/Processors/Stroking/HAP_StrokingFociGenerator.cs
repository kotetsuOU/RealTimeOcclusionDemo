using System.Collections.Generic;
using UnityEngine;

#nullable enable

namespace Features.Haptics.Processors
{
    /// <summary>
    /// 撫で動作（Stroking）向けに、球表面と近接した手点群重心 (TrackedCluster.Centroid) の位置へ
    /// 時分割 (STM) または同時複数焦点データを生成する純粋計算クラス。
    /// </summary>
    public static class HAP_StrokingFociGenerator
    {
        /// <summary>
        /// 条件を満たしたクラスタ重心群から、焦点データリストを生成します。
        /// 1点のみヒットした際に <paramref name="enableSinglePointCircleSTM"/> が有効であれば、
        /// Static 変調環境下でも FociSTM が確実に動作・知覚されるよう微小円軌道フレームを生成します。
        /// </summary>
        public static List<HAP_FociGenerator.ClusterFociData> Generate(
            IReadOnlyList<TrackedCluster> activeClusters,
            Vector3 touchDirection,
            HapticsSTMMode stmMode,
            HapticsTrackMode trackMode,
            float sequentialSTMFrequency,
            float defaultIntensityPascal,
            Vector3 offset,
            bool enableSinglePointCircleSTM = true,
            float singlePointSTMRadius = 0.004f,
            int singlePointSTMSamples = 12)
        {
            var result = new List<HAP_FociGenerator.ClusterFociData>();
            if (activeClusters == null || activeClusters.Count == 0) return result;

            Vector3 normalizedNormal = touchDirection.sqrMagnitude > 1e-6f
                ? touchDirection.normalized
                : Vector3.up;

            bool useTimeDivision = stmMode == HapticsSTMMode.FociSTM
                || (stmMode == HapticsSTMMode.GainSTM && trackMode == HapticsTrackMode.Sequential);

            if (useTimeDivision)
            {
                TrackedCluster representative = new TrackedCluster
                {
                    Centroid = activeClusters[0].Centroid,
                    Normal = normalizedNormal,
                    Force = 1.0f,
                    IsAlive = true
                };

                var fociData = new HAP_FociGenerator.ClusterFociData(representative)
                {
                    UseSTM = true,
                    IsGainSTM = (stmMode == HapticsSTMMode.GainSTM),
                    STMFrequency = sequentialSTMFrequency
                };

                if (activeClusters.Count == 1 && enableSinglePointCircleSTM && singlePointSTMRadius > 0f && singlePointSTMSamples >= 2)
                {
                    Vector3 center = activeClusters[0].Centroid + offset;
                    BuildOrthonormalBasis(normalizedNormal, out Vector3 tangentU, out Vector3 tangentV);
                    float stepRad = (2f * Mathf.PI) / singlePointSTMSamples;

                    for (int s = 0; s < singlePointSTMSamples; s++)
                    {
                        float angle = s * stepRad;
                        Vector3 p = center + (tangentU * Mathf.Cos(angle) + tangentV * Mathf.Sin(angle)) * singlePointSTMRadius;
                        fociData.STMFrames.Add(new List<Vector3> { p });
                    }
                }
                else
                {
                    for (int i = 0; i < activeClusters.Count; i++)
                    {
                        Vector3 focusPos = activeClusters[i].Centroid + offset;
                        fociData.STMFrames.Add(new List<Vector3> { focusPos });
                    }
                }

                result.Add(fociData);
            }
            else
            {
                for (int i = 0; i < activeClusters.Count; i++)
                {
                    Vector3 focusPos = activeClusters[i].Centroid + offset;
                    TrackedCluster clusterCopy = new TrackedCluster
                    {
                        Centroid = activeClusters[i].Centroid,
                        Normal = normalizedNormal,
                        Force = 1.0f,
                        IsAlive = true
                    };

                    var fociData = new HAP_FociGenerator.ClusterFociData(clusterCopy);
                    fociData.SequentialFoci.Add(new HAP_FocusPoint(focusPos, defaultIntensityPascal));
                    result.Add(fociData);
                }
            }

            return result;
        }

        private static void BuildOrthonormalBasis(Vector3 normal, out Vector3 tangentU, out Vector3 tangentV)
        {
            Vector3 reference = Mathf.Abs(normal.y) < 0.99f ? Vector3.up : Vector3.right;
            tangentU = Vector3.Cross(normal, reference).normalized;
            tangentV = Vector3.Cross(normal, tangentU).normalized;
        }
    }
}

