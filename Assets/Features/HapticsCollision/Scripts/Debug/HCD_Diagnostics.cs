using System.Collections.Generic;
using UnityEngine;
using Core.Logging;
using Features.HapticsCollision.Processors;

namespace Features.HapticsCollision.Debug
{
    /// <summary>
    /// HCD パイプラインおよび各プロセッサ（距離判定・クラスタリング）の
    /// 定期デバッグログ出力と GPU 診断バッファ管理を担当する専用診断クラス。
    /// コア処理クラスからログ出力・計測用バッファの責務を分離します。
    /// </summary>
    public sealed class HCD_Diagnostics
    {
        private const int LogIntervalFrames = 120;

#pragma warning disable 0649 // ComputeBuffer.GetData 経由で GPU から書き込まれるため未代入警告を抑止
        private struct PointCollisionData
        {
            public int isColliding;
            public float distance;
            public Vector3 pointPos;
            public Vector3 hitPoint;
            public Vector3 hitNormal;
        }
#pragma warning restore 0649

        private ComputeBuffer _diagnosticBuffer;
        private readonly uint[] _diagInit = { 0u, 0u, uint.MaxValue, 0u };
        private readonly uint[] _diagReadback = new uint[4];
        private readonly PointCollisionData[] _diagSingleResult = new PointCollisionData[1];

        private int _lastPipelineLogFrame = -LogIntervalFrames;

        /// <summary>
        /// Mesh モードの距離計算ディスパッチ前に診断用 ComputeBuffer をバインドし、
        /// 今フレームで GPU 診断カウントを有効化すべきかを返します。
        /// </summary>
        public bool PrepareMeshDiagnostics(ComputeShader shader, int kernelMesh, Object logTarget)
        {
            if (_diagnosticBuffer == null)
            {
                _diagnosticBuffer = new ComputeBuffer(4, sizeof(uint));
            }
            shader.SetBuffer(kernelMesh, "DiagnosticBuffer", _diagnosticBuffer);

            bool shouldLog = false;
#if UNITY_EDITOR
            shouldLog = AppLogger.IsEnabled(logTarget, HCD_Pipeline.TagDistanceProcessor)
                        && Time.frameCount % LogIntervalFrames == 0;
#endif
            if (shouldLog)
            {
                _diagnosticBuffer.SetData(_diagInit);
                shader.SetInt("EnableDiagnostics", 1);
            }
            else
            {
                shader.SetInt("EnableDiagnostics", 0);
            }

            return shouldLog;
        }

        /// <summary>
        /// Mesh モードのディスパッチ後に GPU 診断バッファを読み戻し、
        /// メッシュ Bounds・グリッド設定・最近接点情報をログ出力します。
        /// </summary>
        public void LogMeshModeIfNeeded(
            bool shouldLog,
            Object logTarget,
            ComputeBuffer resultBuffer,
            int pointCount,
            HCD_MeshBaker meshBaker,
            HCD_SpatialGridBuilder gridBuilder,
            int registeredFiltersCount,
            float maxThresh)
        {
#if UNITY_EDITOR
            if (!shouldLog || _diagnosticBuffer == null) return;

            _diagnosticBuffer.GetData(_diagReadback);
            string minDistStr = "N/A";
            string closestInfo = string.Empty;

            if (_diagReadback[2] != uint.MaxValue)
            {
                uint dist025mm = _diagReadback[2] >> 20;
                int bestIdx = (int)(_diagReadback[2] & 0xFFFFFu);
                minDistStr = $"{dist025mm * 0.25f:F1}mm";
                if (resultBuffer != null && bestIdx >= 0 && bestIdx < pointCount)
                {
                    resultBuffer.GetData(_diagSingleResult, 0, bestIdx, 1);
                    var r = _diagSingleResult[0];
                    Vector3 deltaMm = (r.pointPos - r.hitPoint) * 1000f;
                    closestInfo = $" | pt={r.pointPos:F3} hit={r.hitPoint:F3} delta=({deltaMm.x:+0.0;-0.0;0.0}, {deltaMm.y:+0.0;-0.0;0.0}, {deltaMm.z:+0.0;-0.0;0.0})mm";
                }
            }

            Bounds bounds = meshBaker.MeshBounds;
            AppLogger.Log(logTarget, HCD_Pipeline.TagDistanceProcessor,
                $"MeshFilter Mode Debug:\n" +
                $"  TargetTransform    : {meshBaker.TargetTransform?.name} (pos={meshBaker.TargetTransform?.position})\n" +
                $"  Registered Filters : {registeredFiltersCount}\n" +
                $"  Combined Instances  : {meshBaker.ValidInstanceCount}\n" +
                $"  Vertices / Triangles: {meshBaker.Vertices?.Length ?? 0} / {meshBaker.TrianglesCount}\n" +
                $"  World Bounds        : min={bounds.min:F3} max={bounds.max:F3} size={bounds.size:F3}\n" +
                $"  Grid Cell Size      : {gridBuilder.CellSize:F4}  (16x16x16 grid, 127 tris/cell max)\n" +
                $"  Total Padding       : {gridBuilder.TotalPadding:F4}m  (thresh={maxThresh:F4})\n" +
                $"  GPU Point Diag      : inAABB={_diagReadback[0]}/{pointCount}, foundTri={_diagReadback[1]}, minDist={minDistStr}, colliding={_diagReadback[3]}{closestInfo}");
#endif
        }

        /// <summary>
        /// HCD_Pipeline の Readback 完了時のサマリーログを一定間隔で出力します。
        /// </summary>
        public void LogPipelineSummaryIfNeeded(
            Object logTarget,
            ClusterAggregationMode aggregationMode,
            ClusterPositionSource positionSource,
            List<Vector3> centroids,
            List<int> counts,
            int pointsCount,
            int trackedCount)
        {
#if UNITY_EDITOR
            if (!AppLogger.IsEnabled(logTarget, HCD_Pipeline.TagPipeline)) return;
            if (Time.frameCount - _lastPipelineLogFrame < LogIntervalFrames) return;

            _lastPipelineLogFrame = Time.frameCount;
            int totalClusterPoints = 0;
            for (int i = 0; i < counts.Count; i++) totalClusterPoints += counts[i];

            AppLogger.Log(logTarget, HCD_Pipeline.TagPipeline,
                $"Mode: {aggregationMode} ({positionSource}) | " +
                $"GPU Clusters: {centroids.Count} (pts={totalClusterPoints}/{pointsCount}) | Tracked: {trackedCount}");
#endif
        }

        /// <summary>
        /// 空間クラスタリングプロセッサの設定・状態を一定間隔でログ出力します。
        /// </summary>
        public static void LogClusteringIfNeeded(
            Object logTarget,
            float cellSize,
            int maxClusters,
            ClusterAggregationMode aggregationMode,
            ClusterPositionSource positionSource,
            float distanceWeightPower,
            bool precisionMode)
        {
#if UNITY_EDITOR
            if (!AppLogger.IsEnabled(logTarget, HCD_Pipeline.TagSpatialClusteringProcessor)
                || Time.frameCount % LogIntervalFrames != 0)
            {
                return;
            }

            AppLogger.Log(logTarget, HCD_Pipeline.TagSpatialClusteringProcessor,
                $"SpatialClustering Debug:\n" +
                $"  CellSize            : {cellSize:F3}m (MaxClusters={maxClusters})\n" +
                $"  AggregationMode     : {aggregationMode}\n" +
                $"  PositionSource      : {positionSource}\n" +
                $"  DistanceWeightPower : {distanceWeightPower:F2}\n" +
                $"  PrecisionMode       : {precisionMode}");
#endif
        }

        /// <summary>
        /// 診断用 ComputeBuffer を解放します。
        /// </summary>
        public void Release()
        {
            _diagnosticBuffer?.Release();
            _diagnosticBuffer = null;
        }
    }
}

