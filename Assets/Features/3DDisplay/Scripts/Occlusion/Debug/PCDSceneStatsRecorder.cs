// =============================================================================
// PCDSceneStatsRecorder.cs
// -----------------------------------------------------------------------------
// シーン統計（手の3D点数・仮想オブジェクト画素数・実測点群画素数・背景画素数）を
// 32スロットのリングバッファ + CommandBuffer 非同期リードバックでステレオ各眼ごとに
// 欠損なく計測し、集計・ファイル出力・ログ出力を行うランタイムマネージャ。
//
// ※ IsCapturing == false の間はバッファ確保・GPUディスパッチを一切行わないため、
//    通常のレンダリングや Nsight 計測へのオーバーヘッドはゼロです。
// =============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using Core.Logging;

/// <summary>
/// シーン統計（点数・画素数）のランタイム計測コントローラーおよび CLI ブートストラップ。
/// </summary>
public static class PCDSceneStatsRecorder
{
    private enum RecorderState
    {
        Idle,
        Warmup,
        Capturing,
        Finalizing
    }

    private struct SlotPendingMeta
    {
        public int FrameIndex;
        public double ElapsedSeconds;
        public string CameraName;
        public int ScreenWidth;
        public int ScreenHeight;
        public int HandPointCount;
        public int TotalInputPointCount;
        public bool HasVirtualDepth;
    }

    private const int RingBufferSlotCount = 32;
    private const int CounterUintsPerSlot = 4;

    private static RecorderState _state = RecorderState.Idle;
    private static double _warmupStartTime;
    private static double _captureStartTime;
    private static double _lastPeriodicLogTime;
    private static float _delaySec;
    private static float _durationSec;
    private static string _outputDirectory;
    private static bool _quitOnComplete;

    private static ComputeBuffer[] _ringBuffers;
    private static bool[] _slotInUse;
    private static SlotPendingMeta[] _slotMetas;
    private static Action<AsyncGPUReadbackRequest>[] _slotCallbacks;
    private static int _nextSlotCursor;
    private static int _pendingReadbacks;
    private static int _droppedSampleCount;

    private static readonly List<PCDSceneStatsSample> _samples = new List<PCDSceneStatsSample>(4096);

#if UNITY_6000_5_OR_NEWER
    private static readonly Dictionary<EntityId, string> _cameraNameCache = new Dictionary<EntityId, string>();
#else
    private static readonly Dictionary<int, string> _cameraNameCache = new Dictionary<int, string>();
#endif

    private static PCDSceneStatsRunner _runner;
    private static bool _quittingHookRegistered;

    /// <summary> GPU 統計カーネルを実行すべき状態（計測フェーズ中）かどうか。 </summary>
    public static bool IsCapturing => _state == RecorderState.Capturing;

    /// <summary> ウォームアップまたは計測が進行中かどうか。 </summary>
    public static bool IsActive => _state != RecorderState.Idle;

    /// <summary> ウォームアップ待機中かどうか。 </summary>
    public static bool IsWarmingUp => _state == RecorderState.Warmup;

    /// <summary> 計測経過秒数（Capturing 中、またはウォームアップ中の残り時間計算用）。 </summary>
    public static double ElapsedSeconds => _state == RecorderState.Capturing
        ? Math.Max(0.0, Time.realtimeSinceStartupAsDouble - _captureStartTime)
        : 0.0;

    /// <summary> 目標計測秒数。 </summary>
    public static float TargetDurationSeconds => _durationSec;

    /// <summary> これまでに読み戻しが完了したサンプル数。 </summary>
    public static int CollectedSampleCount => _samples.Count;

    /// <summary> リングバッファ満杯等によりスキップされたサンプル数。 </summary>
    public static int DroppedSampleCount => _droppedSampleCount;

    /// <summary> 直近の計測完了時に生成された Inspector 表示用簡易サマリー。 </summary>
    public static string LastCompactSummary { get; private set; } = string.Empty;

    /// <summary> 直近に出力されたサマリーテキストファイルのパス。 </summary>
    public static string LastSummaryFilePath { get; private set; } = string.Empty;

    /// <summary> 直近の出力先ディレクトリパス。 </summary>
    public static string LastOutputDirectory { get; private set; } = string.Empty;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticState()
    {
        ReleaseBuffers();
        _state = RecorderState.Idle;
        _samples.Clear();
        _cameraNameCache.Clear();
        _runner = null;
        _pendingReadbacks = 0;
        _droppedSampleCount = 0;
        _nextSlotCursor = 0;
        LastCompactSummary = string.Empty;
        LastSummaryFilePath = string.Empty;
        LastOutputDirectory = string.Empty;

        if (!_quittingHookRegistered)
        {
            Application.quitting += OnApplicationQuitting;
            _quittingHookRegistered = true;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void CheckCommandLineAutoStart()
    {
        // Editor 上では Inspector ボタンから明示的に開始するため CLI 自動開始しない
        if (Application.isEditor)
        {
            return;
        }

        string[] args = Environment.GetCommandLineArgs();
        bool hasStatsFlag = false;
        float delaySec = 10f;
        float durationSec = 10f;
        string outputDir = null;
        bool quitOnComplete = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "-pcd-stats", StringComparison.OrdinalIgnoreCase))
            {
                hasStatsFlag = true;
            }
            else if (string.Equals(arg, "-pcd-stats-delay", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedDelay))
                {
                    delaySec = Mathf.Max(0f, parsedDelay);
                }
            }
            else if (string.Equals(arg, "-pcd-stats-duration", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (float.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedDur))
                {
                    durationSec = Mathf.Max(0.5f, parsedDur);
                }
            }
            else if (string.Equals(arg, "-pcd-stats-out", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                outputDir = args[++i];
            }
            else if (string.Equals(arg, "-pcd-stats-quit", StringComparison.OrdinalIgnoreCase))
            {
                quitOnComplete = true;
            }
        }

        if (!hasStatsFlag)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(outputDir))
        {
            string exeDir = Path.GetDirectoryName(Application.dataPath);
            outputDir = string.IsNullOrEmpty(exeDir) ? "PCDStats" : Path.Combine(exeDir, "PCDStats");
        }

        StartRecording(delaySec, durationSec, outputDir, quitOnComplete);
    }

    private static void OnApplicationQuitting()
    {
        if (_state == RecorderState.Capturing || _state == RecorderState.Warmup)
        {
            if (_samples.Count > 0 || _pendingReadbacks > 0)
            {
                _quitOnComplete = false;
                StopAndFinalize();
            }
        }
        ReleaseBuffers();
    }

    /// <summary>
    /// シーン統計（手の点数・画素種別数）の計測を開始する。
    /// </summary>
    public static void StartRecording(float delaySec, float durationSec, string outputDir, bool quitOnComplete = false)
    {
        if (_state != RecorderState.Idle)
        {
            LogStatsWarning("既にシーン統計計測が進行中のため、新規開始をスキップしました。");
            return;
        }

        if (!Application.isPlaying)
        {
            LogStatsWarning("シーン統計計測は PlayMode または Standalone 実行時のみ開始できます。");
            return;
        }

        _delaySec = Mathf.Max(0f, delaySec);
        _durationSec = Mathf.Max(0.5f, durationSec);
        _outputDirectory = string.IsNullOrWhiteSpace(outputDir) ? "Assets/HandTrackingData/SceneStats" : outputDir;
        _quitOnComplete = quitOnComplete;

        _samples.Clear();
        _pendingReadbacks = 0;
        _droppedSampleCount = 0;
        _nextSlotCursor = 0;
        AllocateRingBuffers();
        EnsureRunner();

        double now = Time.realtimeSinceStartupAsDouble;
        _warmupStartTime = now;
        _lastPeriodicLogTime = now;

        if (_delaySec > 0f)
        {
            _state = RecorderState.Warmup;
            _captureStartTime = now + _delaySec;
            LogStatsInfo($"シーン統計計測を予約しました (ウォームアップ: {_delaySec:F1} 秒 → 計測: {_durationSec:F1} 秒, 出力先: {_outputDirectory})");
        }
        else
        {
            _state = RecorderState.Capturing;
            _captureStartTime = now;
            LogStatsInfo($"シーン統計計測を開始しました (計測時間: {_durationSec:F1} 秒, 出力先: {_outputDirectory})");
        }
    }

    /// <summary>
    /// 実行中のシーン統計計測を停止し、未完了リードバックを待機した上で集計・ファイル出力を行う。
    /// </summary>
    public static void StopAndFinalize()
    {
        if (_state == RecorderState.Idle || _state == RecorderState.Finalizing)
        {
            return;
        }

        _state = RecorderState.Finalizing;
        double measuredDuration = Math.Max(0.0, Time.realtimeSinceStartupAsDouble - _captureStartTime);

        try
        {
            if (_pendingReadbacks > 0)
            {
                AsyncGPUReadback.WaitAllRequests();
            }

            if (_samples.Count > 0)
            {
                string report = PCDSceneStatsCalculator.BuildSummaryReport(
                    _samples,
                    measuredDuration,
                    out string compactText,
                    out List<PCDSceneStatsSummaryRow> summaryRows);

                PCDSceneStatsCalculator.ExportFiles(
                    _outputDirectory,
                    _samples,
                    report,
                    summaryRows,
                    out string summaryTxtPath,
                    out string summaryCsvPath,
                    out string framesCsvPath);

                LastCompactSummary = compactText;
                LastSummaryFilePath = summaryTxtPath;
                LastOutputDirectory = Path.GetDirectoryName(summaryTxtPath);

                if (_droppedSampleCount > 0)
                {
                    compactText += $"\n※バッファ満杯により {_droppedSampleCount} パスをスキップ";
                    LastCompactSummary = compactText;
                }

                LogStatsInfo($"シーン統計計測が完了しました:\n{report}\n出力ファイル:\n  Summary TXT : {summaryTxtPath}\n  Summary CSV : {summaryCsvPath}\n  Frames CSV  : {framesCsvPath}");
            }
            else
            {
                LastCompactSummary = "計測中に有効な描画パスが検出されませんでした（点群未入力またはカメラ描画停止状態）。";
                LogStatsWarning(LastCompactSummary);
            }
        }
        catch (Exception ex)
        {
            LastCompactSummary = $"シーン統計の集計・保存中にエラーが発生しました: {ex.Message}";
            LogStatsError($"シーン統計の集計・保存中にエラーが発生しました: {ex}");
        }
        finally
        {
            ReleaseBuffers();
            DestroyRunner();
            _state = RecorderState.Idle;

            if (_quitOnComplete)
            {
#if !UNITY_EDITOR
                Application.Quit(0);
#endif
            }
        }
    }

    /// <summary>
    /// PCDPreProcessStage の ProjectPoints 直後に呼び出され、
    /// OriginTypeMap の各画素種別数と投影前仮想画素数をリングバッファ経由で非同期取得する。
    /// </summary>
    internal static void EnqueueGpuStatsPass(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx)
    {
        if (_state != RecorderState.Capturing || _ringBuffers == null)
        {
            return;
        }

        var k = ctx.Kernels;
        if (k == null || k.ClearSceneStatsCounter < 0 || k.CountSceneStats < 0)
        {
            return;
        }

        if (ctx.StaticMeshCounterBuffer == null || !ctx.StaticMeshCounterBuffer.IsValid())
        {
            return;
        }

        int slot = AcquireFreeSlot();
        if (slot < 0)
        {
            _droppedSampleCount++;
            return;
        }

        ComputeBuffer slotBuffer = _ringBuffers[slot];
        if (slotBuffer == null || !slotBuffer.IsValid())
        {
            _slotInUse[slot] = false;
            _droppedSampleCount++;
            return;
        }

        _slotInUse[slot] = true;
        _pendingReadbacks++;

        _slotMetas[slot] = new SlotPendingMeta
        {
            FrameIndex = Time.frameCount,
            ElapsedSeconds = Math.Max(0.0, Time.realtimeSinceStartupAsDouble - _captureStartTime),
            CameraName = GetCachedCameraName(ctx.Camera),
            ScreenWidth = ctx.ScreenWidth,
            ScreenHeight = ctx.ScreenHeight,
            HandPointCount = ctx.UseExternal ? ctx.ExternalCount : ctx.PointCount,
            TotalInputPointCount = ctx.PointCount,
            HasVirtualDepth = ctx.HasVirtualDepth && ctx.Settings.enableVirtualDepthIntegration
        };

        // 1. スロットカウンター初期化 & _StaticMeshCounter_RW[0] のスナップショット取得
        cmd.SetComputeBufferParam(cs, k.ClearSceneStatsCounter, PCDShaderConstants.SceneStatsCounter_RW, slotBuffer);
        cmd.SetComputeBufferParam(cs, k.ClearSceneStatsCounter, PCDShaderConstants.StaticMeshCounter_RW, ctx.StaticMeshCounterBuffer);
        cmd.DispatchCompute(cs, k.ClearSceneStatsCounter, 1, 1, 1);

        // 2. OriginTypeMap 上の画素種別（0:実測点群, 1:判定対象仮想, 2:背景）を並列集計
        cmd.SetComputeTextureParam(cs, k.CountSceneStats, PCDShaderConstants.OriginTypeMap, ctx.Resources.OriginTypeMap);
        cmd.SetComputeBufferParam(cs, k.CountSceneStats, PCDShaderConstants.SceneStatsCounter_RW, slotBuffer);
        cmd.DispatchCompute(cs, k.CountSceneStats, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);

        // 3. CommandBuffer 順序を保ったまま非同期リードバックを予約
        cmd.RequestAsyncReadback(slotBuffer, _slotCallbacks[slot]);
    }

    private static int AcquireFreeSlot()
    {
        for (int i = 0; i < RingBufferSlotCount; i++)
        {
            int idx = (_nextSlotCursor + i) % RingBufferSlotCount;
            if (!_slotInUse[idx])
            {
                _nextSlotCursor = (idx + 1) % RingBufferSlotCount;
                return idx;
            }
        }
        return -1;
    }

    private static void OnSlotReadback(int slot, AsyncGPUReadbackRequest request)
    {
        if (_slotInUse == null || slot < 0 || slot >= _slotInUse.Length)
        {
            return;
        }

        _slotInUse[slot] = false;
        _pendingReadbacks = Math.Max(0, _pendingReadbacks - 1);

        if (request.hasError || (_state != RecorderState.Capturing && _state != RecorderState.Finalizing))
        {
            return;
        }

        var data = request.GetData<uint>();
        if (data.Length < CounterUintsPerSlot)
        {
            return;
        }

        SlotPendingMeta meta = _slotMetas[slot];
        _samples.Add(new PCDSceneStatsSample
        {
            FrameIndex = meta.FrameIndex,
            ElapsedSeconds = meta.ElapsedSeconds,
            CameraName = meta.CameraName,
            ScreenWidth = meta.ScreenWidth,
            ScreenHeight = meta.ScreenHeight,
            HandPointCount = meta.HandPointCount,
            TotalInputPointCount = meta.TotalInputPointCount,
            VirtualPixelsPreProj = meta.HasVirtualDepth ? data[3] : 0u,
            EvalVirtualPixels = data[1],
            ProjectedHandPixels = data[0],
            BackgroundPixels = data[2]
        });
    }

    private static string GetCachedCameraName(Camera cam)
    {
        if (cam == null) return "UnknownCamera";

#if UNITY_6000_5_OR_NEWER
        EntityId camId = cam.GetEntityId();
#else
        int camId = cam.GetInstanceID();
#endif
        if (_cameraNameCache.TryGetValue(camId, out string cachedName))
        {
            return cachedName;
        }

        string name = string.IsNullOrEmpty(cam.name) ? "UnnamedCamera" : cam.name;
        _cameraNameCache[camId] = name;
        return name;
    }

    private static void AllocateRingBuffers()
    {
        ReleaseBuffers();

        _ringBuffers = new ComputeBuffer[RingBufferSlotCount];
        _slotInUse = new bool[RingBufferSlotCount];
        _slotMetas = new SlotPendingMeta[RingBufferSlotCount];
        _slotCallbacks = new Action<AsyncGPUReadbackRequest>[RingBufferSlotCount];

        for (int i = 0; i < RingBufferSlotCount; i++)
        {
            int capturedSlot = i;
            _ringBuffers[i] = new ComputeBuffer(CounterUintsPerSlot, sizeof(uint), ComputeBufferType.Default);
            _slotCallbacks[i] = req => OnSlotReadback(capturedSlot, req);
        }
    }

    private static void ReleaseBuffers()
    {
        if (_ringBuffers != null)
        {
            for (int i = 0; i < _ringBuffers.Length; i++)
            {
                if (_ringBuffers[i] != null)
                {
                    _ringBuffers[i].Release();
                    _ringBuffers[i] = null;
                }
            }
            _ringBuffers = null;
        }

        _slotInUse = null;
        _slotMetas = null;
        _slotCallbacks = null;
    }

    private static void EnsureRunner()
    {
        if (_runner != null) return;

        var go = new GameObject("PCDSceneStatsRunner");
        go.hideFlags = HideFlags.HideAndDontSave;
        UnityEngine.Object.DontDestroyOnLoad(go);
        _runner = go.AddComponent<PCDSceneStatsRunner>();
    }

    private static void DestroyRunner()
    {
        if (_runner != null)
        {
            UnityEngine.Object.Destroy(_runner.gameObject);
            _runner = null;
        }
    }

    private static void TickRunner()
    {
        double now = Time.realtimeSinceStartupAsDouble;

        if (_state == RecorderState.Warmup)
        {
            if (now - _warmupStartTime >= _delaySec)
            {
                _state = RecorderState.Capturing;
                _captureStartTime = now;
                _lastPeriodicLogTime = now;
                LogStatsInfo($"ウォームアップ完了、シーン統計の記録を開始しました (計測時間: {_durationSec:F1} 秒)。");
            }
        }
        else if (_state == RecorderState.Capturing)
        {
            double elapsed = now - _captureStartTime;
            if (now - _lastPeriodicLogTime >= 2.0)
            {
                _lastPeriodicLogTime = now;
                LogStatsInfo($"シーン統計計測中... ({elapsed:F1} / {_durationSec:F1} 秒, 取得サンプル数: {_samples.Count})");
            }

            if (elapsed >= _durationSec)
            {
                StopAndFinalize();
            }
        }
    }

    private static void LogStatsInfo(string msg)
    {
        var ctrl = PCDOcclusionPipelineController.Instance;
        if (ctrl != null)
            AppLogger.Log(ctrl, PCD_LogTriggers.TagStats, msg);
        else
            AppLogger.Log(PCD_LogTriggers.TagStats, msg);
    }

    private static void LogStatsWarning(string msg)
    {
        var ctrl = PCDOcclusionPipelineController.Instance;
        if (ctrl != null)
            AppLogger.LogWarning(ctrl, PCD_LogTriggers.TagStats, msg);
        else
            AppLogger.LogWarning(PCD_LogTriggers.TagStats, msg);
    }

    private static void LogStatsError(string msg)
    {
        var ctrl = PCDOcclusionPipelineController.Instance;
        if (ctrl != null)
            AppLogger.LogError(ctrl, PCD_LogTriggers.TagStats, msg);
        else
            AppLogger.LogError(PCD_LogTriggers.TagStats, msg);
    }

    /// <summary>
    /// ウォームアップおよび計測時間の進行をメインスレッドで監視する隠しランナー。
    /// </summary>
    private sealed class PCDSceneStatsRunner : MonoBehaviour
    {
        private void Update()
        {
            TickRunner();
        }

        private void OnDestroy()
        {
            if (_runner == this)
            {
                _runner = null;
            }
            ReleaseBuffers();
        }
    }
}

