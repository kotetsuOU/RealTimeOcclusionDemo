using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

/// <summary>
/// オクルージョン計算済みの結果マップ（またはデバッグマップ）を
/// カメラのターゲットカラーテクスチャへ Blit 描画するパスを構築するビルダークラスです。
/// </summary>
internal class PCDBlitPassBuilder
{
    private class BlitPassData
    {
        internal TextureHandle sourceImage;
        internal TextureHandle cameraTarget;
        internal bool enablePixelTagMap;
        internal bool enableOcclusionMap;
        internal bool useDirectGpuImageBuffer;
        internal RTHandle directGpuImageMap;
    }

    public void EnqueueBlitPass(
        RenderGraph renderGraph,
        UniversalResourceData resourceData,
        PCDRendererFeature.PCDRenderSettings settings,
        PCDRenderGraphHandles handles)
    {
        bool isDebugDisplay = settings.enablePixelTagMap || settings.enableOcclusionMap
            || (settings.debugPatternId >= 0 && settings.debugPatternId < 256)
            || (settings.debugSectorId >= 0 && settings.debugSectorId <= 10);
        TextureHandle sourceImage = isDebugDisplay ? handles.debugDisplayMap : handles.finalImage;

        // BackBuffer 直描でない場合は cameraColor を差し替え、URP の FinalBlitPass に直接 Blit させる（中間 4K Blit 削減）
        if (!resourceData.isActiveTargetBackBuffer && sourceImage.IsValid())
        {
            resourceData.cameraColor = sourceImage;
            return;
        }

        using (var builder = renderGraph.AddRasterRenderPass<BlitPassData>("PCD Blit Pass", out var data))
        {
            data.cameraTarget = resourceData.activeColorTexture;
            data.directGpuImageMap = null;
            data.enablePixelTagMap = settings.enablePixelTagMap;
            data.enableOcclusionMap = settings.enableOcclusionMap;
            data.useDirectGpuImageBuffer = false;
            data.sourceImage = sourceImage;
            builder.UseTexture(data.sourceImage, AccessFlags.Read);

            builder.SetRenderAttachment(data.cameraTarget, 0, AccessFlags.ReadWrite);
            builder.SetRenderFunc(static (BlitPassData passData, RasterGraphContext context) =>
            {
                Blitter.BlitTexture(context.cmd, passData.sourceImage, new Vector2(1, 1), 0.0f, false);
            });
        }
    }
}
