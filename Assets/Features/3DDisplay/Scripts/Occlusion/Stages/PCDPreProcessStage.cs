// =============================================================================
// PCDPreProcessStage.cs
// -----------------------------------------------------------------------------
// オクルージョンパイプラインの前段処理を担うステージ。
//
// 実行するサブステージ:
//   1. バッファマージ（外部+内部バッファの結合）
//   2. グローバルパラメータ設定
//   3. マップクリア
//   4. 仮想深度マップからの初期化
//   5. 3D点群のスクリーンスペースへの投影
//   6. 密度計算とLOD
// =============================================================================
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// クリア・投影・密度/LOD計算を行う前段処理ステージ。
/// </summary>
internal class PCDPreProcessStage : IPCDPipelineStage
{
    private const string KEYWORD_GRID_8 = "GRID_SIZE_8";
    private const string KEYWORD_GRID_16 = "GRID_SIZE_16";
    private const string KEYWORD_GRID_32 = "GRID_SIZE_32";

    private int _lastMergedFrame = -1;
    private ComputeBuffer _lastMergedExtBuffer;
    private ComputeBuffer _lastMergedIntBuffer;
    private ComputeBuffer _lastMergedDstBuffer;
    private int _lastMergedExtCount;
    private int _lastMergedIntCount;

    public bool ShouldExecute(PCDPipelineContext ctx) => true; // 常に実行

    public void Execute(CommandBuffer cmd, PCDPipelineContext ctx)
    {
        var cs = ctx.ComputeShader;
        var s = ctx.Settings;

        // バッファの結合（外部＋内部が両方存在する場合）
        MergeExternalAndInternalBuffers(cmd, cs, ctx);

        // コンピュートシェーダーのグローバルパラメータを設定
        SetGlobalComputeParams(cmd, cs, ctx);

        bool runInitFromCamera = ctx.HasVirtualDepth && s.enableVirtualDepthIntegration;

        // ステージ1: 中間RTテクスチャのクリア
        ExecuteStageClearMaps(cmd, cs, ctx, runInitFromCamera);

        // ステージ2: 仮想深度マップからの初期化
        ExecuteStageInitFromCamera(cmd, cs, ctx, runInitFromCamera);

        // ステージ3: 3D点群のスクリーンスペースへの投影
        ExecuteStageProjectPoints(cmd, cs, ctx);

        // 統計計測が有効な場合のみ、投影直後の画素種別数・投影前仮想画素数を集計して非同期リードバック
        if (PCDSceneStatsRecorder.IsCapturing)
        {
            PCDSceneStatsRecorder.EnqueueGpuStatsPass(cmd, cs, ctx);
        }

        // ステージ4-8: 密度計算とLOD
        ExecuteStageDensityAndLOD(cmd, cs, ctx);
    }

    // =========================================================================
    // バッファ結合
    // =========================================================================

    private void MergeExternalAndInternalBuffers(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx)
    {
        if (!ctx.UseExternal || ctx.ExternalCount <= 0 || ctx.InternalCount <= 0)
            return;

        // 2眼カメラ等による同一フレーム・同一バッファの重複マージを防止
        int frame = Time.frameCount;
        if (_lastMergedFrame == frame &&
            _lastMergedExtBuffer == ctx.ExternalBuffer &&
            _lastMergedIntBuffer == ctx.InternalBuffer &&
            _lastMergedDstBuffer == ctx.CombinedBuffer &&
            _lastMergedExtCount == ctx.ExternalCount &&
            _lastMergedIntCount == ctx.InternalCount)
        {
            return;
        }
        _lastMergedFrame = frame;
        _lastMergedExtBuffer = ctx.ExternalBuffer;
        _lastMergedIntBuffer = ctx.InternalBuffer;
        _lastMergedDstBuffer = ctx.CombinedBuffer;
        _lastMergedExtCount = ctx.ExternalCount;
        _lastMergedIntCount = ctx.InternalCount;

        var k = ctx.Kernels;

        // 外部バッファを結合先の先頭にコピー
        cmd.SetComputeBufferParam(cs, k.MergeBuffer, PCDShaderConstants.MergeDstBuffer, ctx.CombinedBuffer);
        cmd.SetComputeBufferParam(cs, k.MergeBuffer, PCDShaderConstants.MergeSrcBuffer, ctx.ExternalBuffer);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeSrcOffset, 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeDstOffset, 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeCopyCount, ctx.ExternalCount);
        int mergeGroupsExt = (ctx.ExternalCount + 255) / 256;
        cmd.DispatchCompute(cs, k.MergeBuffer, mergeGroupsExt, 1, 1);

        // 内部バッファを結合先の外部バッファの後ろにコピー
        cmd.SetComputeBufferParam(cs, k.MergeBuffer, PCDShaderConstants.MergeSrcBuffer, ctx.InternalBuffer);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeSrcOffset, 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeDstOffset, ctx.ExternalCount);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MergeCopyCount, ctx.InternalCount);
        int mergeGroupsInt = (ctx.InternalCount + 255) / 256;
        cmd.DispatchCompute(cs, k.MergeBuffer, mergeGroupsInt, 1, 1);
    }

    // =========================================================================
    // グローバルパラメータ設定
    // =========================================================================

    private void SetGlobalComputeParams(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx)
    {
        var s = ctx.Settings;
        cmd.SetComputeIntParam(cs, PCDShaderConstants.PointCount, ctx.PointCount);
        cmd.SetComputeVectorParam(cs, PCDShaderConstants.ScreenParams, ctx.ScreenParams);
        cmd.SetComputeMatrixParam(cs, PCDShaderConstants.ViewMatrix, ctx.ViewMatrix);
        cmd.SetComputeMatrixParam(cs, PCDShaderConstants.ViewProjMatrix, ctx.ViewProjMatrix);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.DensityThreshold_e, s.densityThreshold_e);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.NeighborhoodParam_p_prime, s.neighborhoodParam_p_prime);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.GradientThreshold_g_th, s.gradientThreshold_g_th);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.KernelType, (int)s.kernelType);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EvaluationMode, (int)s.evaluationMode);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MinOccludedSectors, s.minOccludedSectors);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MaxConsecutiveEmptySectors, s.maxConsecutiveEmptySectors);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.MinSearchLevel, s.minSearchLevel);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.Alpha, s.exponentAlpha);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.OcclusionThreshold, s.occlusionThreshold);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.OcclusionThreshold_T_ave, s.occlusionThreshold_T_ave);
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.OcclusionThreshold_T_loc, s.occlusionThreshold_T_loc);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.UseSectorSpecificThreshold, s.useSectorSpecificThreshold ? 1 : 0);
        if (s.useSectorSpecificThreshold && s.sectorThreshold_T_loc != null && s.sectorThreshold_T_loc.Length >= 8)
        {
            Vector4 sec0to3 = new Vector4(s.sectorThreshold_T_loc[0], s.sectorThreshold_T_loc[1], s.sectorThreshold_T_loc[2], s.sectorThreshold_T_loc[3]);
            Vector4 sec4to7 = new Vector4(s.sectorThreshold_T_loc[4], s.sectorThreshold_T_loc[5], s.sectorThreshold_T_loc[6], s.sectorThreshold_T_loc[7]);
            cmd.SetComputeVectorParam(cs, PCDShaderConstants.SectorThreshold_T_loc_0to3, sec0to3);
            cmd.SetComputeVectorParam(cs, PCDShaderConstants.SectorThreshold_T_loc_4to7, sec4to7);
        }
        cmd.SetComputeFloatParam(cs, PCDShaderConstants.OcclusionFadeWidth, s.occlusionFadeWidth);

        if (s.patternLutWords != null && s.patternLutWords.Length >= 8)
        {
            cmd.SetComputeIntParams(cs, PCDShaderConstants.PatternLUT, s.patternLutWords);
        }

        bool isLutMode = s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.RotationLUT36 ||
                         s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.PatternLUT256;
        bool useDensityLut = s.useDensityAdaptiveLut && isLutMode && s.densityLutCount > 0 &&
                             s.densityLutThresholds != null && s.densityLutThresholds.Length >= 2 &&
                             s.densityLutWords != null && s.densityLutWords.Length >= s.densityLutCount * 8;
        cmd.SetComputeIntParam(cs, PCDShaderConstants.UseDensityAdaptiveLUT, useDensityLut ? 1 : 0);
        if (useDensityLut)
        {
            cmd.SetComputeIntParam(cs, PCDShaderConstants.DensityLutCount, s.densityLutCount);
            cmd.SetComputeVectorArrayParam(cs, PCDShaderConstants.DensityLutThresholds, s.densityLutThresholds);
            cmd.SetComputeIntParams(cs, PCDShaderConstants.DensityPatternLUT, s.densityLutWords);
        }

        // 提案手法の各最適化フラグ
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EnableTagBasedOptimization, s.enableTagBasedOptimization ? 1 : 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EnableTypeAwareDensity, s.enableTypeAwareDensity ? 1 : 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EnableSoftOcclusionFade, s.enableSoftOcclusionFade ? 1 : 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EnableJointBilateralHoleFilling, (s.holeFillingMethod != PCDRendererFeature.PCD_HoleFillingMethod.None) ? 1 : 0);

        // リバースZバッファへの対応フラグをセット
        cmd.SetComputeIntParam(cs, PCDShaderConstants.IsReversedZ, SystemInfo.usesReversedZBuffer ? 1 : 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.IsHalfMirrorEnabled, ctx.IsHalfMirrorEnabled ? 1 : 0);

        // 仮想物体における密度倍率
        uint densityMultiplier = System.Math.Max(1u, s._dynamicMultiplierRuntimeValue);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.StaticMeshDensityMultiplier, (int)densityMultiplier);

        // デバッグ表示有効フラグ (無効時は1x1ダミーOriginMapへのUAV書き込みをスキップして競合防止)
        bool isDebugDisplay = s.enablePixelTagMap || s.enableOcclusionMap ||
                              (s.debugPatternId >= 0 && s.debugPatternId < 256) ||
                              (s.debugSectorId >= 0 && s.debugSectorId <= 10) ||
                              s.recordPixelTagMap;
        cmd.SetComputeIntParam(cs, PCDShaderConstants.EnableDebugDisplay, isDebugDisplay ? 1 : 0);

        // グリッドサイズに対応するシェーダーキーワードを切り替え（定数文字列を使用し文字列生成を回避）
        int gs = (int)s.gridSize;
        cmd.DisableShaderKeyword(KEYWORD_GRID_8);
        cmd.DisableShaderKeyword(KEYWORD_GRID_16);
        cmd.DisableShaderKeyword(KEYWORD_GRID_32);
        string activeKeyword = gs == 8 ? KEYWORD_GRID_8 : (gs == 32 ? KEYWORD_GRID_32 : KEYWORD_GRID_16);
        cmd.EnableShaderKeyword(activeKeyword);

        // 近傍サイズ参照元モード (0: _MinSearchLevel固定, 1: グリッド直接参照, 2: フル解像度マップ参照)
        int neighborhoodSourceMode = s.enableGradientCorrection ? 2 : (s.enableDensityBasedLOD ? 1 : 0);
        cmd.SetComputeIntParam(cs, PCDShaderConstants.NeighborhoodSourceMode, neighborhoodSourceMode);
    }

    // =========================================================================
    // ステージ1: マップクリア
    // =========================================================================

    private void ExecuteStageClearMaps(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx, bool runInitFromCamera)
    {
        var k = ctx.Kernels;
        var r = ctx.Resources;
        var s = ctx.Settings;

        // InitFromCamera が実行される場合は全ピクセルを上書きするため、ClearMaps の全画面書き込みを省略する
        if (!runInitFromCamera)
        {
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.ColorMap_RW, r.ColorMap);
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.DepthMap_RW,
                s.recordIntegratedDepthMap ? r.IntegratedDepthMap : r.DepthMap);
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.ViewPositionMap_RW, r.ViewPositionMap);
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.OcclusionResultMap_RW, r.OcclusionResultMap);
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.OcclusionValueMap_RW, r.OcclusionValueMap);

            var clearFinalImageTarget = (s.holeFillingMethod != PCDRendererFeature.PCD_HoleFillingMethod.None) ? r.FinalImage : r.OcclusionResultMap;
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.FinalImage_RW, clearFinalImageTarget);

            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
            cmd.SetComputeTextureParam(cs, k.ClearMaps, PCDShaderConstants.OriginMap_RW, r.DebugDisplayMap);
            cmd.DispatchCompute(cs, k.ClearMaps, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
        }

        // カウンターのクリアは仮想深度統合が有効な場合のみ実行
        if (runInitFromCamera)
        {
            cmd.SetComputeBufferParam(cs, k.ClearCounter, PCDShaderConstants.StaticMeshCounter_RW, ctx.StaticMeshCounterBuffer);
            cmd.DispatchCompute(cs, k.ClearCounter, 1, 1, 1);
        }
    }

    // =========================================================================
    // ステージ2: 仮想深度マップからの初期化
    // =========================================================================

    private void ExecuteStageInitFromCamera(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx, bool runInitFromCamera)
    {
        var k = ctx.Kernels;
        var r = ctx.Resources;

        if (runInitFromCamera)
        {
            cmd.SetComputeIntParam(cs, PCDShaderConstants.UseVirtualDepth, 1);
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.VirtualDepthMap, ctx.VirtualDepthTexture);

            if (ctx.CameraColorTexture.IsValid())
            {
                cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.CameraColorTexture, ctx.CameraColorTexture);
            }

            var depthMap = ctx.Settings.recordIntegratedDepthMap ? r.IntegratedDepthMap : r.DepthMap;
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.DepthMap_RW, depthMap);
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.ColorMap_RW, r.ColorMap);
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.ViewPositionMap_RW, r.ViewPositionMap);
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
            cmd.SetComputeTextureParam(cs, k.InitFromCamera, PCDShaderConstants.OriginMap_RW, r.DebugDisplayMap);

            cmd.SetComputeBufferParam(cs, k.InitFromCamera, PCDShaderConstants.StaticMeshCounter_RW, ctx.StaticMeshCounterBuffer);
            cmd.SetComputeMatrixParam(cs, PCDShaderConstants.InverseProjectionMatrix, ctx.InverseProjectionMatrix);
            cmd.DispatchCompute(cs, k.InitFromCamera, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
        }
        else
        {
            cmd.SetComputeIntParam(cs, PCDShaderConstants.UseVirtualDepth, 0);
        }
    }

    // =========================================================================
    // ステージ3: 3D点群のスクリーンスペースへの投影
    // =========================================================================

    private void ExecuteStageProjectPoints(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx)
    {
        var k = ctx.Kernels;
        var r = ctx.Resources;
        var depthMap = ctx.Settings.recordIntegratedDepthMap ? r.IntegratedDepthMap : r.DepthMap;

        cmd.SetComputeBufferParam(cs, k.ProjectPoints, PCDShaderConstants.PointBuffer, ctx.PointBuffer);
        cmd.SetComputeTextureParam(cs, k.ProjectPoints, PCDShaderConstants.ColorMap_RW, r.ColorMap);
        cmd.SetComputeTextureParam(cs, k.ProjectPoints, PCDShaderConstants.DepthMap_RW, depthMap);
        cmd.SetComputeTextureParam(cs, k.ProjectPoints, PCDShaderConstants.ViewPositionMap_RW, r.ViewPositionMap);
        cmd.SetComputeTextureParam(cs, k.ProjectPoints, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
        int projectGroups = (ctx.PointCount + 255) / 256;
        cmd.DispatchCompute(cs, k.ProjectPoints, projectGroups, 1, 1);
    }

    // =========================================================================
    // ステージ4〜8: 密度計算とLOD
    // =========================================================================

    private void ExecuteStageDensityAndLOD(CommandBuffer cmd, ComputeShader cs, PCDPipelineContext ctx)
    {
        if (!ctx.NeedsNeighborhoodSize)
            return;

        var k = ctx.Kernels;
        var r = ctx.Resources;
        var s = ctx.Settings;
        var depthMap = s.recordIntegratedDepthMap ? r.IntegratedDepthMap : r.DepthMap;

        bool isLutMode = s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.RotationLUT36 ||
                         s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.PatternLUT256;
        bool needDensityCalc = s.enableDensityBasedLOD || (s.useDensityAdaptiveLut && isLutMode && s.densityLutCount > 0);

        if (needDensityCalc)
        {
            // ステージ4〜6: 各グリッドセルの最小深度(Z-Min)・点群密度・近傍探索レベル・密度ビンを一括算出
            cmd.SetComputeTextureParam(cs, k.CalcDensity, PCDShaderConstants.DepthMap, depthMap);
            cmd.SetComputeTextureParam(cs, k.CalcDensity, PCDShaderConstants.OriginTypeMap, r.OriginTypeMap);
            cmd.SetComputeTextureParam(cs, k.CalcDensity, PCDShaderConstants.GridLevelMap_RW, r.GridLevelMap);
            cmd.SetComputeTextureParam(cs, k.CalcDensity, PCDShaderConstants.GridDensityBinMap_RW, r.GridDensityBinMap);
            cmd.DispatchCompute(cs, k.CalcDensity, ctx.GridGroupsX, ctx.GridGroupsY, 1);
        }

        if (s.enableDensityBasedLOD)
        {
            // ステージ7: メディアンフィルターでグリッドレベルを平滑化
            int gridThreadX = (ctx.GridGroupsX + 15) / 16;
            int gridThreadY = (ctx.GridGroupsY + 15) / 16;
            cmd.SetComputeTextureParam(cs, k.GridMedianFilter, PCDShaderConstants.GridLevelMap, r.GridLevelMap);
            cmd.SetComputeTextureParam(cs, k.GridMedianFilter, PCDShaderConstants.FilteredGridLevelMap_RW, r.FilteredGridLevelMap);
            cmd.DispatchCompute(cs, k.GridMedianFilter, Mathf.Max(1, gridThreadX), Mathf.Max(1, gridThreadY), 1);
        }

        // ステージ8: デバッグ記録時のみフル解像度展開を行う（勾配補正有効時は後続の ApplyGradient が書き込み、
        // 勾配補正無効・記録なし時は各ステージが FilteredGridLevelMap を直接参照するため 4K 展開を省略する）。
        if (s.recordNeighborhoodMap && !s.enableGradientCorrection)
        {
            var targetMap = r.NeighborhoodMap;

            if (s.enableDensityBasedLOD)
            {
                cmd.SetComputeTextureParam(cs, k.CalcNeighborhoodSize, PCDShaderConstants.FilteredGridLevelMap, r.FilteredGridLevelMap);
                cmd.SetComputeTextureParam(cs, k.CalcNeighborhoodSize, PCDShaderConstants.NeighborhoodSizeMap_RW, targetMap);
                cmd.DispatchCompute(cs, k.CalcNeighborhoodSize, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
            }
            else
            {
                cmd.SetComputeTextureParam(cs, k.FillNeighborhoodSizeWithMinLevel, PCDShaderConstants.NeighborhoodSizeMap_RW, targetMap);
                cmd.DispatchCompute(cs, k.FillNeighborhoodSizeWithMinLevel, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
            }
        }
    }
}
