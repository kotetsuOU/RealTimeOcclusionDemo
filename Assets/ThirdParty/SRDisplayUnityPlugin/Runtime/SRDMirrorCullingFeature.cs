#pragma warning disable 0618, 0672

using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_6000_0_OR_NEWER
using UnityEngine.Rendering.RenderGraphModule;
#endif

namespace SRD.Core
{
    /// <summary>
    /// URP Culling ステージの前に ScriptableCullingParameters / Camera.cullingMatrix を
    /// 鏡像 Projection * View 行列へ強制的に適用・同期する ScriptableRendererFeature。
    /// </summary>
    public class SRDMirrorCullingFeature : ScriptableRendererFeature
    {
        [System.Serializable]
        public class FeatureSettings
        {
            [Tooltip("鏡像カリングのオーバーライドを有効化")]
            public bool enableMirrorCulling = true;

            [Tooltip("SRDの LeftEyeCamera / RightEyeCamera のみを対象にする")]
            public bool filterSRDEyeCamerasOnly = true;

            [Tooltip("RenderPassイベント (Culling準備前への挿入のため BeforeRenderingPrePasses を推奨)")]
            public RenderPassEvent renderPassEvent = RenderPassEvent.BeforeRenderingPrePasses;
        }

        public FeatureSettings settings = new FeatureSettings();
        private SRDMirrorCullingPass _cullingPass;
#if UNITY_6000_5_OR_NEWER
        private readonly Dictionary<EntityId, bool> _eyeCameraCache = new Dictionary<EntityId, bool>();
#else
        private readonly Dictionary<int, bool> _eyeCameraCache = new Dictionary<int, bool>();
#endif

        public override void Create()
        {
            _eyeCameraCache.Clear();
            _cullingPass = new SRDMirrorCullingPass(settings);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (!settings.enableMirrorCulling) return;
            if (renderingData.cameraData.cameraType == CameraType.Preview) return;

            if (settings.filterSRDEyeCamerasOnly)
            {
                Camera cam = renderingData.cameraData.camera;
                if (cam == null) return;
#if UNITY_6000_5_OR_NEWER
                EntityId id = cam.GetEntityId();
#else
                int id = cam.GetInstanceID();
#endif
                if (!_eyeCameraCache.TryGetValue(id, out bool isEye))
                {
                    string camName = cam.name;
                    isEye = camName.Contains("LeftEyeCamera") || camName.Contains("RightEyeCamera");
                    _eyeCameraCache[id] = isEye;
                }
                if (!isEye) return;
            }

            renderer.EnqueuePass(_cullingPass);
        }
    }

    public class SRDMirrorCullingPass : ScriptableRenderPass
    {
        private readonly SRDMirrorCullingFeature.FeatureSettings _settings;

        public SRDMirrorCullingPass(SRDMirrorCullingFeature.FeatureSettings settings)
        {
            _settings = settings;
            renderPassEvent = settings.renderPassEvent;
        }

#if UNITY_6000_0_OR_NEWER
        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            if (cameraData?.camera != null)
            {
                Camera cam = cameraData.camera;
                cam.cullingMatrix = cam.projectionMatrix * cam.worldToCameraMatrix;
            }
        }
#else
        public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
        {
            Camera cam = renderingData.cameraData.camera;
            if (cam != null)
            {
                cam.cullingMatrix = cam.projectionMatrix * cam.worldToCameraMatrix;
            }
        }

        public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
        {
            Camera cam = renderingData.cameraData.camera;
            if (cam == null) return;

            if (cam.TryGetCullingParameters(out ScriptableCullingParameters cullingParams))
            {
                cullingParams.cullingMatrix = cam.projectionMatrix * cam.worldToCameraMatrix;
                renderingData.cullResults = context.Cull(ref cullingParams);
            }
        }
#endif
    }
}

#pragma warning restore 0618, 0672
