// =============================================================================
// PCDPointBufferManager.cs
// -----------------------------------------------------------------------------
// 点群データとGPUバッファの管理を一元化するクラス。
//
// 【データソースの種類】
//   1. 外部バッファ (External): GPU側で直接生成された点群バッファ
//      - RsGlobalPointCloudManager 等から SetExternalBuffer() で設定
//   2. 内部バッファ (Internal): CPU側で構築された点群データ
//      - PCV_Data (動的点群) + 静的メッシュ頂点 → MergeAndCachePoints() で統合
//
// 【バッファ結合の流れ】
//   外部のみ → externalBuffer をそのまま使用
//   内部のみ → pointBuffer をそのまま使用
//   両方あり → combinedBuffer に結合（GPU側の MergeBuffer カーネルで実行）
//
// 注: RTHandle の管理は PCDResourcePool が担当するようになりました。
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using Core.Logging;

public class PCDPointBufferManager
{
    // 点群データの1点分を表す構造体
    public struct Point
    {
        public Vector3 position;
        public Vector3 color;
        public uint originType; // 0 = PointCloud（動的点群）, 1 = StaticMesh（静的メッシュからの頂点）
    }

    // --- 内部バッファ管理 (CPUベースの点群用) ---
    private ComputeBuffer _pointBuffer;
    private int _pointCount = 0;
    private Point[] _pointsCache;
    private bool _isDataDirty = false; // データが変更され、再構築が必要かどうか

    // --- 外部バッファ管理 (GPU側の直接連携用) ---
    private ComputeBuffer _externalPointBuffer;
    private int _externalPointCount = 0;
    private bool _useExternalBuffer = false;

    // --- 仮想接触バッファ管理 ---
    private Point[] _virtualContactPoints;
    private int _virtualContactPointCount = 0;

    // --- 結合バッファ (外部バッファ + 内部バッファ) ---
    private ComputeBuffer _combinedBuffer;

    private PCV_Data _dynamicData; // CPU側から提供される動的点群データ
    private const int STRIDE = 28; // 1要素のデータサイズ: sizeof(float)*3 + sizeof(float)*3 + sizeof(uint)

    // 各種プロパティへのアクセス

    public ComputeBuffer PointBuffer => _pointBuffer;
    public int PointCount => _pointCount;
    public ComputeBuffer ExternalPointBuffer => _externalPointBuffer;
    public int ExternalPointCount => _externalPointCount;
    public bool UseExternalBuffer => _useExternalBuffer;
    public ComputeBuffer CombinedBuffer => _combinedBuffer;
    public bool IsDataDirty => _isDataDirty;

    // 外部から渡されるGPUバッファを設定する
    public void SetExternalBuffer(ComputeBuffer buffer, int count)
    {
        ComputeBuffer prevBuffer = _externalPointBuffer;
        bool prevUse = _useExternalBuffer;

        if (buffer != null && buffer.IsValid())
        {
            _externalPointBuffer = buffer;
            _externalPointCount = count;
            _useExternalBuffer = true;
        }
        else
        {
            _useExternalBuffer = false;
            _externalPointBuffer = null;
            _externalPointCount = 0;
        }

        // 外部バッファの有効状態またはバッファ参照が変わった場合のみ内部再構築とログ出力を行う
        // （毎フレーム変動する点群数 count の変化だけでは内部 CPU バッファを再構築しない）
        if (prevUse != _useExternalBuffer || prevBuffer != _externalPointBuffer)
        {
            _isDataDirty = true;
            AppLogger.Log(PCD_LogTriggers.TagBuffer, $"External buffer state changed: useExternalBuffer={_useExternalBuffer}, count={_externalPointCount}");
        }
    }

    // CPUから更新される動的な点群データをセットする
    public void SetPointCloudData(PCV_Data data)
    {
        // 参照が変わった、または頂点数が変わった場合はダーティフラグを立てる
        if (_dynamicData != data || (data != null && _dynamicData != null && _dynamicData.PointCount != data.PointCount))
        {
            _dynamicData = data;
            _isDataDirty = true;
        }
        else if (data == null && _dynamicData != null)
        {
            _dynamicData = null;
            _isDataDirty = true;
        }
    }

    // 仮想接触ポイントの配列をセットする
    public void SetVirtualContactPoints(Point[] points, int count)
    {
        if (count != _virtualContactPointCount || points != _virtualContactPoints)
        {
            _virtualContactPoints = points;
            _virtualContactPointCount = count;
            _isDataDirty = true;
        }
    }

    // 動的メッシュの更新を強制するためにダーティフラグを立てる
    public void SetDataDirty()
    {
        _isDataDirty = true;
    }

    // データに変更があった場合のみ、キャッシュの再構築とバッファ更新をおこなう
    public void Update()
    {
        if (_isDataDirty)
        {
            MergeAndCachePoints();
            UpdateComputeBuffer();
        }
    }

    // 必要に応じて、外部バッファと内部バッファを結合するためのバッファサイズを確保・再確保する
    public void EnsureCombinedBuffer(int totalCount)
    {
        if (_combinedBuffer == null || !_combinedBuffer.IsValid() || _combinedBuffer.count < totalCount)
        {
            _combinedBuffer?.Release();
            _combinedBuffer = new ComputeBuffer(totalCount, STRIDE);
        }
    }

    // CPU側の動的点群と仮想接触ポイントを一つのPoint構造体配列（キャッシュ）に統合する
    private void MergeAndCachePoints()
    {
        int dataPointCount = 0;
        // 外部バッファ（GPU）を使わない場合のみ、CPU側の点群データを統合対象とする
        if (!_useExternalBuffer && _dynamicData != null && _dynamicData.PointCount > 0)
        {
            dataPointCount = _dynamicData.PointCount;
        }

        // 合計の頂点数
        _pointCount = dataPointCount + _virtualContactPointCount;

        // 点数がゼロなら配列を破棄して終了
        if (_pointCount == 0)
        {
            _pointsCache = null;
            return;
        }

        // 配列の確保が必要なら十分なサイズを確保する（再生成によるGCを削減）
        if (_pointsCache == null || _pointsCache.Length < _pointCount)
        {
            int newSize = Mathf.Max(_pointCount, _pointsCache != null ? _pointsCache.Length * 2 : 1024);
            _pointsCache = new Point[newSize];
        }

        int cacheIndex = 0;

        // 1. CPU動的点群データを配列へ格納
        if (dataPointCount > 0)
        {
            for (int i = 0; i < dataPointCount; i++)
            {
                _pointsCache[cacheIndex] = new Point
                {
                    position = _dynamicData.Vertices[i],
                    color = new Vector3(_dynamicData.Colors[i].r, _dynamicData.Colors[i].g, _dynamicData.Colors[i].b),
                    originType = 0
                };
                cacheIndex++;
            }
        }

        // 2. 仮想接触ポイント（CPU側で生成された面上の点群）を配列へ格納
        if (_virtualContactPointCount > 0 && _virtualContactPoints != null)
        {
            System.Array.Copy(_virtualContactPoints, 0, _pointsCache, cacheIndex, _virtualContactPointCount);
            cacheIndex += _virtualContactPointCount;
        }
    }

    // 結合・キャッシュされた頂点情報をもとに、ComputeShaderへ渡すためのバッファを更新する
    private void UpdateComputeBuffer()
    {
        if (_pointCount == 0 || _pointsCache == null)
        {
            _pointBuffer?.Release();
            _pointBuffer = null;
            _isDataDirty = false;
            return;
        }

        // バッファが未割り当てか、サイズが不足している場合のみ再生成する
        if (_pointBuffer == null || !_pointBuffer.IsValid() || _pointBuffer.count < _pointCount)
        {
            int oldSize = (_pointBuffer != null && _pointBuffer.IsValid()) ? _pointBuffer.count : 0;
            _pointBuffer?.Release();
            int newSize = Mathf.Max(_pointCount, Mathf.Max(oldSize * 2, 1024));
            _pointBuffer = new ComputeBuffer(newSize, STRIDE);
        }

        // キャッシュした頂点配列のうち、有効な部分だけをGPU側へ転送
        _pointBuffer.SetData(_pointsCache, 0, 0, _pointCount);
        if (_pointCount > 0 && _isDataDirty)
        {
            AppLogger.Log(PCD_LogTriggers.TagBuffer, $"ComputeBuffer updated with {_pointCount} points (Internal).");
        }
        _isDataDirty = false;
    }

    // システムの破棄時に、割り当てた全GPUバッファ(ComputeBuffer)と参照を適切に解放・クリアする
    public void Cleanup()
    {
        AppLogger.Log(PCD_LogTriggers.TagBuffer, "Cleaned up point buffers.");

        _pointBuffer?.Release();
        _pointBuffer = null;

        _combinedBuffer?.Release();
        _combinedBuffer = null;

        _pointsCache = null;
        _dynamicData = null;

        _externalPointBuffer = null;
        _useExternalBuffer = false;
    }
}
