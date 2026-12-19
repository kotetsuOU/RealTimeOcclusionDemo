using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Experimental.Rendering;

/// <summary>
/// RenderGraph に対して、オクルージョン計算用の Compute Shader パス (UnsafePass) を
/// 登録・構築するビルダークラスです。
/// </summary>
internal class PCDComputePassBuilder
{
    public PCDRenderGraphHandles EnqueueComputePass(
        RenderGraph renderGraph,
        PCDContextBuilder.PreComputeData preData,
        PCDRendererFeature.PCDRenderSettings settings,
        PCDResourcePool resources,
        PCDPointBufferManager bufferManager,
        ComputeBuffer staticMeshCounterBuffer,
        PCDKernelRegistry kernels,
        ComputeShader computeShader,
        IPCDPipelineStage[] stages)
    {
        var outHandles = new PCDRenderGraphHandles();
        const string PROFILER_TAG = "PCDRendering";

        using (var builder = renderGraph.AddUnsafePass<PCDPipelineContext>(PROFILER_TAG, out var ctx))
        {
            builder.AllowGlobalStateModification(true);

            // --- コンテキストの構築 ---
            ctx.ComputeShader = computeShader;
            ctx.Settings = settings;
            ctx.Kernels = kernels;
            ctx.Resources = resources;
            ctx.Stages = stages;
            ctx.Camera = preData.Camera;
            ctx.ScreenWidth = preData.ScreenWidth;
            ctx.ScreenHeight = preData.ScreenHeight;
            ctx.ScreenParams = new Vector4(preData.ScreenWidth, preData.ScreenHeight, 0, 0);
            
            ctx.ViewMatrix = preData.ViewMatrix;
            ctx.ViewProjMatrix = preData.ViewProjMatrix;
            ctx.InverseProjectionMatrix = preData.InverseProjectionMatrix;

            int gs = (int)settings.gridSize;
            if (gs == 0) gs = 16;
            ctx.ThreadGroupsX = (preData.ScreenWidth + 7) / 8;
            ctx.ThreadGroupsY = (preData.ScreenHeight + 7) / 8;
            ctx.GridGroupsX = (preData.ScreenWidth + gs - 1) / gs;
            ctx.GridGroupsY = (preData.ScreenHeight + gs - 1) / gs;

            ctx.HasVirtualDepth = preData.HasVirtualDepth;
            ctx.HasVirtualObjects = preData.HasVirtualObjects;
            ctx.IsHalfMirrorEnabled = preData.IsHalfMirrorEnabled;
            bool useInPlaceOcclusion = PCDResourceRequirements.CanUseInPlaceOcclusion(settings);
            ctx.UseInPlaceOcclusion = useInPlaceOcclusion;
            ctx.StaticMeshCounterBuffer = staticMeshCounterBuffer;

            // --- バッファの設定 ---
            bool useExternal = bufferManager.UseExternalBuffer && bufferManager.ExternalPointBuffer != null;
            ctx.UseExternal = useExternal;
            if (useExternal)
            {
                ctx.ExternalBuffer = bufferManager.ExternalPointBuffer;
                ctx.ExternalCount = bufferManager.ExternalPointCount >= 0 ? bufferManager.ExternalPointCount : bufferManager.ExternalPointBuffer.count;
                ctx.InternalBuffer = bufferManager.PointBuffer;
                ctx.InternalCount = bufferManager.PointCount;
                ctx.CombinedBuffer = bufferManager.CombinedBuffer;
            }
            ctx.PointBuffer = preData.ActiveBuffer;
            ctx.PointCount = preData.ActiveCount;

            // --- 仮想深度テクスチャ ---
            if (preData.HasVirtualDepth)
            {
                ctx.VirtualDepthTexture = preData.ResourceData.cameraDepthTexture;
            }
            else
            {
                var virtualDepthFallbackDesc = new TextureDesc(1, 1)
                {
                    colorFormat = GraphicsFormatUtility.GetGraphicsFormat(RenderTextureFormat.RFloat, false)
                };
                ctx.VirtualDepthTexture = renderGraph.CreateTexture(virtualDepthFallbackDesc);
            }
            builder.UseTexture(ctx.VirtualDepthTexture, AccessFlags.Read);

            // --- カメラカラーテクスチャ ---
            if (preData.HasVirtualDepth && preData.ResourceData.activeColorTexture.IsValid())
            {
                ctx.CameraColorTexture = preData.ResourceData.activeColorTexture;
            }
            else
            {
                var cameraColorFallbackDesc = new TextureDesc(1, 1)
                {
                    colorFormat = GraphicsFormatUtility.GetGraphicsFormat(RenderTextureFormat.ARGBFloat, false)
                };
                ctx.CameraColorTexture = renderGraph.CreateTexture(cameraColorFallbackDesc);
            }
            builder.UseTexture(ctx.CameraColorTexture, AccessFlags.Read);

            // --- RenderGraph テクスチャインポート ---
            if (settings.recordIntegratedDepthMap)
            {
                outHandles.integratedDepthMap = renderGraph.ImportTexture(resources.IntegratedDepthMap);
            }

            if (settings.recordNeighborhoodMap)
            {
                outHandles.neighborhoodMap = renderGraph.ImportTexture(resources.NeighborhoodMap);
            }

            if (settings.recordNeighborCountMap)
            {
                outHandles.neighborCountMap = renderGraph.ImportTexture(resources.NeighborCountMap);
            }

            if (settings.recordOcclusionDebugMap || settings.recordPixelTagMap)
            {
                outHandles.occlusionValueMap = renderGraph.ImportTexture(resources.OcclusionValueMap);
            }

            bool isDebugDisplay = settings.enablePixelTagMap || settings.enableOcclusionMap
                || (settings.debugPatternId >= 0 && settings.debugPatternId < 256)
                || (settings.debugSectorId >= 0 && settings.debugSectorId <= 10);
            if (isDebugDisplay)
            {
                outHandles.debugDisplayMap = renderGraph.ImportTexture(resources.DebugDisplayMap);
                builder.UseTexture(outHandles.debugDisplayMap, AccessFlags.Write);
            }

            bool useHoleFilling = settings.holeFillingMethod != PCDRendererFeature.PCD_HoleFillingMethod.None;
            outHandles.finalImage = renderGraph.ImportTexture(
                useInPlaceOcclusion ? resources.ColorMap : (useHoleFilling ? resources.FinalImage : resources.OcclusionResultMap));
            builder.UseTexture(outHandles.finalImage, AccessFlags.Write);

            // --- Compute 実行関数の登録 (static ラムダにより毎フレームのクロージャ GC を抑止) ---
            builder.SetRenderFunc(static (PCDPipelineContext passCtx, UnsafeGraphContext graphCtx) =>
            {
                var cmd = CommandBufferHelpers.GetNativeCommandBuffer(graphCtx.cmd);
                IPCDPipelineStage[] passStages = passCtx.Stages;
                if (passStages == null)
                {
                    return;
                }

                for (int i = 0; i < passStages.Length; i++)
                {
                    IPCDPipelineStage stage = passStages[i];
                    if (stage.ShouldExecute(passCtx))
                    {
                        stage.Execute(cmd, passCtx);
                    }
                }
            });

            // デバッグデータを非同期読込する場合、または統計計測中はカリングを無効化
            if (settings.recordOcclusionDebugMap || settings.recordPixelTagMap || settings.recordIntegratedDepthMap || settings.recordNeighborhoodMap || settings.recordNeighborCountMap || PCDSceneStatsRecorder.IsCapturing)
            {
                builder.AllowPassCulling(false);
            }
        }

        return outHandles;
    }
}
