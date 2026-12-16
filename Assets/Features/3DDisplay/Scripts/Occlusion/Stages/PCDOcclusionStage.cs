// =============================================================================
// PCDOcclusionStage.cs
// -----------------------------------------------------------------------------
// オクルージョン判定コア処理を担うステージ。
// 各ピクセルについて、仮想オブジェクトが点群の手前/奥にあるかを判定する。
// =============================================================================
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// オクルージョン判定ステージ。
/// </summary>
internal class PCDOcclusionStage : IPCDPipelineStage
{
    public bool ShouldExecute(PCDPipelineContext ctx) => true; // 常に実行（内部で分岐）

    public void Execute(CommandBuffer cmd, PCDPipelineContext ctx)
    {
        var cs = ctx.ComputeShader;
        var k = ctx.Kernels;
        var r = ctx.Resources;
        var s = ctx.Settings;

        if (!ctx.HasVirtualObjects)
        {
            if (ctx.UseInPlaceOcclusion)
                return;

            // 仮想オブジェクトが存在しないが、ホールフィリングが有効な場合は ColorMap をそのままコピー
            bool useHoleFilling = s.holeFillingMethod != PCDRendererFeature.PCD_HoleFillingMethod.None;
            if (useHoleFilling)
            {
                cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.ColorMap, r.ColorMap);
                cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.ViewPositionMap, r.ViewPositionMap);
                cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
                cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.OcclusionResultMap_RW, r.OcclusionResultMap);
                cmd.DispatchCompute(cs, k.CopyColorToOcclusion, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
            }
            return;
        }

        if (s.kernelType == PCDRendererFeature.PCD_OcclusionKernel.Skip)
        {
            if (ctx.UseInPlaceOcclusion)
                return;

            // オクルージョン判定をスキップし、色情報をそのままコピー
            cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.ColorMap, r.ColorMap);
            cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.ViewPositionMap, r.ViewPositionMap);
            cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
            cmd.SetComputeTextureParam(cs, k.CopyColorToOcclusion, PCDShaderConstants.OcclusionResultMap_RW, r.OcclusionResultMap);
            cmd.DispatchCompute(cs, k.CopyColorToOcclusion, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
        }
        else
        {
            // フルオクルージョン判定を実行
            cmd.SetComputeIntParam(cs, PCDShaderConstants.InPlaceOcclusion, ctx.UseInPlaceOcclusion ? 1 : 0);
            if (ctx.UseInPlaceOcclusion)
            {
                // SRV/UAV 同時バインド競合を避けるため、読み取り用 _ColorMap には未使用の 1×1 ダミーをバインドし ColorMap に In-place 書き込みする
                cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.ColorMap, r.OcclusionResultMap);
                cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.OcclusionResultMap_RW, r.ColorMap);
            }
            else
            {
                cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.ColorMap, r.ColorMap);
                cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.OcclusionResultMap_RW, r.OcclusionResultMap);
            }
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.ViewPositionMap, r.ViewPositionMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.VirtualDepthMap, ctx.VirtualDepthTexture);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.OriginTypeMap_RW, r.OriginTypeMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.FinalNeighborhoodSizeMap, ctx.ActiveNeighborhoodSizeMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.FilteredGridLevelMap, r.FilteredGridLevelMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.GridDensityBinMap, r.GridDensityBinMap);

            // 深度ピラミッド全レベルをバインド
            for (int i = 0; i < PCDShaderConstants.PYRAMID_LEVELS; i++)
            {
                cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.DepthPyramidRead[i], r.DepthPyramid[i]);
            }

            // デバッグ出力用のフラグとマップ (セクターマスク収集スイープ中やセクタデバッグ表示中も常に有効化)
            bool isSectorMaskSweep = OPE.OPE_SectorMaskCollector.IsCollectingActive;
            bool isDebugSector = (s.debugSectorId >= 0 && s.debugSectorId <= 11);
            bool isDebugPattern = (s.debugPatternId >= 0 && s.debugPatternId < 256);
            int shouldRecordDebug = (s.recordOcclusionDebugMap || s.recordPixelTagMap || s.enablePixelTagMap || s.enableOcclusionMap || s.recordNeighborCountMap || isSectorMaskSweep || isDebugSector || isDebugPattern) ? 1 : 0;
            cmd.SetComputeIntParam(cs, PCDShaderConstants.RecordOcclusionDebug, shouldRecordDebug);

            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.NeighborCountMap_RW, r.NeighborCountMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.OcclusionValueMap_RW, r.OcclusionValueMap);
            cmd.SetComputeTextureParam(cs, k.ComputeOcclusion, PCDShaderConstants.OriginMap_RW, r.DebugDisplayMap);
            cmd.DispatchCompute(cs, k.ComputeOcclusion, ctx.ThreadGroupsX, ctx.ThreadGroupsY, 1);
        }
    }
}
