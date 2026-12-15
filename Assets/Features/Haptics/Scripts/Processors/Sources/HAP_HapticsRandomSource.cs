using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// GPU でサンプリングされた接触面内ランダム点群を用いてテクスチャ感（ノイズ状 STM）を生成するハプティクスソース。
/// </summary>
[System.Serializable]
public class HAP_HapticsRandomSource
{
    [Tooltip("有効にすると、GPUでサンプリングされた接触面内のランダムな座標を用いて、不規則に飛び回るSTMフレーム（ザラザラとしたノイズ感）を生成します。")]
    public bool enabled = false;

    [Tooltip("STMの1サイクルあたりのサンプル（フレーム）数。この数だけランダム座標間を高速移動します。")]
    public int stmSamplesPerCycle = 100;

    [Header("Output Mode")]
    [Tooltip("出力方式。FociStm(ハードウェア再生) か Sequential(毎フレーム1点描画)")]
    public HapticsOutputMode outputMode = HapticsOutputMode.FociStm;

    [Header("Modulation Override")]
    public HapticsModulationOverride modulationOverride = new HapticsModulationOverride();

    private readonly List<Vector3[]> _framesBuffer = new List<Vector3[]>();
    private readonly List<Vector3[]> _singlePointPool = new List<Vector3[]>();
    private readonly Vector3[] _rpsBuffer = new Vector3[17];

    /// <summary>
    /// GPU でサンプリングされたランダムポイントを利用してノイズ状の STM フレームを生成します。
    /// </summary>
    public List<Vector3[]> GenerateSTMFrames(TrackedCluster c, Vector3 offset)
    {
        _framesBuffer.Clear();
        if (!enabled) return _framesBuffer;

        _rpsBuffer[0] = c.Centroid;
        _rpsBuffer[1] = c.Precision.rp00; _rpsBuffer[2] = c.Precision.rp01; _rpsBuffer[3] = c.Precision.rp02; _rpsBuffer[4] = c.Precision.rp03;
        _rpsBuffer[5] = c.Precision.rp04; _rpsBuffer[6] = c.Precision.rp05; _rpsBuffer[7] = c.Precision.rp06; _rpsBuffer[8] = c.Precision.rp07;
        _rpsBuffer[9] = c.Precision.rp08; _rpsBuffer[10] = c.Precision.rp09; _rpsBuffer[11] = c.Precision.rp10; _rpsBuffer[12] = c.Precision.rp11;
        _rpsBuffer[13] = c.Precision.rp12; _rpsBuffer[14] = c.Precision.rp13; _rpsBuffer[15] = c.Precision.rp14; _rpsBuffer[16] = c.Precision.rp15;

        for (int i = 0; i < stmSamplesPerCycle; i++)
        {
            int r = Random.Range(0, 17);
            Vector3 point = _rpsBuffer[r];

            // ゼロベクトル（未初期化点）は重心にフォールバックする
            if (point.sqrMagnitude < 0.0001f) point = c.Centroid;

            Vector3[] slot = AcquireSinglePointSlot(i);
            slot[0] = point + offset;
            _framesBuffer.Add(slot);
        }

        return _framesBuffer;
    }

    private Vector3[] AcquireSinglePointSlot(int index)
    {
        if (index < _singlePointPool.Count)
        {
            return _singlePointPool[index];
        }

        Vector3[] created = new Vector3[1];
        _singlePointPool.Add(created);
        return created;
    }
}

