using UnityEngine;
using System.Collections.Generic;
using Features.Haptics.Processors;

#nullable enable

/// <summary>
/// HAP_BaseObjectHapticsController（足、尻尾、関節などのオブジェクト部位ターゲット）から
/// 焦点データ（ClusterFociData）やシーケンシャルSTMフレームを生成する専用の純粋計算クラスです。
/// </summary>
public static class HAP_ObjectFociGenerator
{
    private static readonly List<HapticsTargetInfo> _activeCandidatesBuffer = new List<HapticsTargetInfo>(16);
    private static readonly List<HAP_FociGenerator.ClusterFociData> _clusterPool = new List<HAP_FociGenerator.ClusterFociData>(16);
    private static readonly List<List<Vector3>> _stmFramePool = new List<List<Vector3>>(16);

    private static HAP_FociGenerator.ClusterFociData AcquireClusterData(
        int poolIndex,
        TrackedCluster cluster,
        bool isGainStm,
        float stmFrequency)
    {
        if (poolIndex < _clusterPool.Count)
        {
            HAP_FociGenerator.ClusterFociData pooled = _clusterPool[poolIndex];
            pooled.Reset(cluster, isGainStm, stmFrequency);
            return pooled;
        }

        var created = new HAP_FociGenerator.ClusterFociData(cluster);
        created.IsGainSTM = isGainStm;
        created.STMFrequency = stmFrequency;
        _clusterPool.Add(created);
        return created;
    }

    private static List<Vector3> AcquireStmFrame(ref int poolIndex)
    {
        if (poolIndex < _stmFramePool.Count)
        {
            List<Vector3> frame = _stmFramePool[poolIndex++];
            frame.Clear();
            return frame;
        }

        var created = new List<Vector3>(1);
        _stmFramePool.Add(created);
        poolIndex++;
        return created;
    }

    /// <summary>
    /// オブジェクトコントローラーの設定とターゲット一覧から焦点データリストを生成します。
    /// </summary>
    public static List<HAP_FociGenerator.ClusterFociData> Generate(
        HAP_BaseObjectHapticsController controller,
        float defaultIntensityPascal,
        Vector3 offset)
    {
        var result = new List<HAP_FociGenerator.ClusterFociData>();
        GenerateInto(controller, defaultIntensityPascal, offset, result);
        return result;
    }

    /// <summary>
    /// オブジェクトコントローラーの設定とターゲット一覧から焦点データを生成し、指定リストへ GC アロケーションなしで格納します。
    /// </summary>
    public static bool GenerateInto(
        HAP_BaseObjectHapticsController controller,
        float defaultIntensityPascal,
        Vector3 offset,
        List<HAP_FociGenerator.ClusterFociData> destination)
    {
        destination.Clear();
        if (controller == null) return false;

        List<HapticsTargetInfo> targetInfos = controller.TargetInfos;
        if (targetInfos == null || targetInfos.Count == 0) return false;

        IReadOnlyList<TrackedCluster>? clusters = null;
        bool includePrecision = true;
        if (controller.onlyTargetHandContact)
        {
            clusters = HAP_TargetContactEvaluator.GetTrackedClusters(controller);
            if (clusters == null || clusters.Count == 0)
            {
                return false;
            }
            includePrecision = HAP_TargetContactEvaluator.ShouldCheckPrecision(controller);
        }

        bool useCustomCycle = controller.autdController != null
            && (controller.stmMode == HapticsSTMMode.FociSTM || (controller.stmMode == HapticsSTMMode.GainSTM && controller.trackMode == HapticsTrackMode.Sequential));

        if (useCustomCycle)
        {
            _activeCandidatesBuffer.Clear();
            for (int i = 0; i < targetInfos.Count; i++)
            {
                HapticsTargetInfo info = targetInfos[i];
                if (info.Transform != null && HAP_TargetContactEvaluator.IsTargetActive(controller, info, clusters, includePrecision))
                {
                    _activeCandidatesBuffer.Add(info);
                }
            }

            if (_activeCandidatesBuffer.Count > 0)
            {
                HapticsTargetInfo first = _activeCandidatesBuffer[0];
                TrackedCluster dummyCluster = new TrackedCluster
                {
                    Centroid = first.Transform.position,
                    Normal = first.TouchDirection.normalized,
                    Force = 1.0f,
                    IsAlive = true
                };

                HAP_FociGenerator.ClusterFociData fociData = AcquireClusterData(
                    0,
                    dummyCluster,
                    controller.stmMode == HapticsSTMMode.GainSTM,
                    controller.sequentialSTMFrequency);
                fociData.UseSTM = true;

                int stmFramePoolIdx = 0;
                for (int i = 0; i < _activeCandidatesBuffer.Count; i++)
                {
                    Vector3 pos = _activeCandidatesBuffer[i].Transform.position;
                    List<Vector3> frame = AcquireStmFrame(ref stmFramePoolIdx);
                    frame.Add(new Vector3(pos.x + offset.x, pos.y + offset.y, pos.z + offset.z));
                    fociData.STMFrames.Add(frame);
                }

                destination.Add(fociData);
            }
        }
        else
        {
            int clusterPoolIdx = 0;
            for (int i = 0; i < targetInfos.Count; i++)
            {
                HapticsTargetInfo info = targetInfos[i];
                if (info.Transform == null) continue;
                if (!HAP_TargetContactEvaluator.IsTargetActive(controller, info, clusters, includePrecision)) continue;

                Vector3 pos = info.Transform.position;
                TrackedCluster dummyCluster = new TrackedCluster
                {
                    Centroid = pos,
                    Normal = info.TouchDirection.normalized,
                    Force = 1.0f,
                    IsAlive = true
                };

                HAP_FociGenerator.ClusterFociData fociData = AcquireClusterData(
                    clusterPoolIdx++,
                    dummyCluster,
                    false,
                    controller.sequentialSTMFrequency);
                fociData.SequentialFoci.Add(new HAP_FocusPoint(pos + offset, defaultIntensityPascal));

                destination.Add(fociData);
            }
        }

        return destination.Count > 0;
    }
}
