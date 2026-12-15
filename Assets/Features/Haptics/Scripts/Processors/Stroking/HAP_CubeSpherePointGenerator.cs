using System.Collections.Generic;
using UnityEngine;

#nullable enable

namespace Features.Haptics.Processors
{
    /// <summary>
    /// 立方体上の球中心点の生成・取得ソースモード。
    /// </summary>
    public enum CubeSpherePointSourceMode
    {
        /// <summary>立方体の上面（ローカル +Y 面）にグリッド状の球中心点を自動配置します。</summary>
        TopSurfaceGrid,
        /// <summary>インスペクタで指定した Transform リストを球中心点として使用します。</summary>
        CustomTransforms,
        /// <summary>上面グリッドとカスタム Transform の両方を使用します。</summary>
        Both
    }

    /// <summary>
    /// 立方体（静的・動的）のローカル形状からワールド空間の球中心点群を算出する純粋計算クラス。
    /// </summary>
    public static class HAP_CubeSpherePointGenerator
    {
        /// <summary>
        /// BoxCollider / MeshFilter / 手動指定サイズから立方体のローカルサイズを解決します。
        /// </summary>
        public static Vector3 ResolveLocalCubeSize(
            Vector3 manualCubeSize,
            BoxCollider? boxCollider = null,
            MeshFilter? meshFilter = null)
        {
            if (boxCollider != null)
            {
                return boxCollider.size;
            }
            if (meshFilter != null && meshFilter.sharedMesh != null)
            {
                return meshFilter.sharedMesh.bounds.size;
            }
            return manualCubeSize;
        }

        /// <summary>
        /// BoxCollider / MeshFilter から立方体のローカル中心オフセットを解決します。
        /// </summary>
        public static Vector3 ResolveLocalCubeCenter(
            BoxCollider? boxCollider = null,
            MeshFilter? meshFilter = null)
        {
            if (boxCollider != null)
            {
                return boxCollider.center;
            }
            if (meshFilter != null && meshFilter.sharedMesh != null)
            {
                return meshFilter.sharedMesh.bounds.center;
            }
            return Vector3.zero;
        }

        /// <summary>
        /// 設定に基づき、ワールド空間における各球の中心座標リストを構築します。
        /// </summary>
        public static void CollectWorldSphereCenters(
            Transform cubeTransform,
            CubeSpherePointSourceMode sourceMode,
            int gridCountX,
            int gridCountZ,
            float surfaceInset,
            float surfaceNormalOffset,
            Vector3 localCubeSize,
            Vector3 localCubeCenter,
            IReadOnlyList<Transform>? customTransforms,
            List<Vector3> outCenters)
        {
            outCenters.Clear();
            if (cubeTransform == null) return;

            if (sourceMode == CubeSpherePointSourceMode.TopSurfaceGrid || sourceMode == CubeSpherePointSourceMode.Both)
            {
                int countX = Mathf.Max(1, gridCountX);
                int countZ = Mathf.Max(1, gridCountZ);

                float topLocalY = localCubeCenter.y + localCubeSize.y * 0.5f + surfaceNormalOffset;
                float spanX = Mathf.Max(0f, localCubeSize.x - 2f * surfaceInset);
                float spanZ = Mathf.Max(0f, localCubeSize.z - 2f * surfaceInset);

                for (int ix = 0; ix < countX; ix++)
                {
                    float tx = countX == 1 ? 0.5f : (float)ix / (countX - 1);
                    float localX = localCubeCenter.x + (tx - 0.5f) * spanX;

                    for (int iz = 0; iz < countZ; iz++)
                    {
                        float tz = countZ == 1 ? 0.5f : (float)iz / (countZ - 1);
                        float localZ = localCubeCenter.z + (tz - 0.5f) * spanZ;

                        Vector3 worldPos = cubeTransform.TransformPoint(new Vector3(localX, topLocalY, localZ));
                        outCenters.Add(worldPos);
                    }
                }
            }

            if ((sourceMode == CubeSpherePointSourceMode.CustomTransforms || sourceMode == CubeSpherePointSourceMode.Both)
                && customTransforms != null)
            {
                for (int i = 0; i < customTransforms.Count; i++)
                {
                    Transform? t = customTransforms[i];
                    if (t != null)
                    {
                        outCenters.Add(t.position);
                    }
                }
            }
        }
    }
}

