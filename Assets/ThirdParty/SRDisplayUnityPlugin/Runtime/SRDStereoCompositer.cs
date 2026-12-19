/*
 * Copyright 2019,2020,2023,2024 Sony Corporation
 */


using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using SRD.Utils;

namespace SRD.Core
{
    internal interface ISRDStereoCompositer : IDisposable
    {
        void Start();
        void Stop();
        bool RegisterSourceStereoTextures(Texture renderTextureL, Texture renderTextureR);
        void RenderStereoComposition(RenderTexture backBuffer);
    }

    public class SRDStereoCompositer: ISRDStereoCompositer
    {
        public static bool FlipRenderTextureX { get; set; } = false;
        public static bool SwapEyes { get; set; } = false;

        private SrdXrTexture _srdSideBySide;
        private SrdXrTexture _srdOut;
        private RenderTexture _outTexture;

        private Texture _sceneLeft;
        private RenderTexture _sideBySide;
        private Material _leftAndRightToSideBySide;
        private SRDManager _srdManager;
#if !UNITY_EDITOR
        private int _diagFrameCount = 0;
#endif

        public SRDStereoCompositer(SRDManager srdManager)
        {
            _leftAndRightToSideBySide = new Material(Shader.Find("Custom/LeftAndRightToSideBySide"));
            _leftAndRightToSideBySide.hideFlags = HideFlags.HideAndDontSave;

            _srdManager = srdManager;
        }

        public bool RegisterSourceStereoTextures(Texture renderTextureL, Texture renderTextureR)
        {
            if ((renderTextureL == null) || (renderTextureR == null))
            {
                Debug.LogError("RenderTextures are not set. Set renderTextures with RegisterSourceStereoTextures function.");
                return false;
            }

            var width = _srdManager.Settings.DeviceInfo.ScreenRect.Width;
            var height = _srdManager.Settings.DeviceInfo.ScreenRect.Height;

            var div = 1;
            if (SRDSceneEnvironment.GetSRDManager().IsPerformancePriorityEnabled)
            {
                div = 2;
            }
            var bufferFormat = SRDCorePlugin.IsARGBHalfSupported() ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGB32;
            if (_sideBySide == null)
            {
                var width2 = _srdManager.Settings.DeviceInfo.ScreenRect.Width * 2;

                var RenderTextureDepth = 24;
                var readWrite = (QualitySettings.desiredColorSpace == ColorSpace.Linear) ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.Default;
                _sideBySide = new RenderTexture(width2 / div, height / div, RenderTextureDepth, bufferFormat,
                                              readWrite);
                _sideBySide.Create();
                _srdSideBySide.texture = _sideBySide.GetNativeTexturePtr();
            }

            if (_outTexture == null)
            {
                _outTexture = new RenderTexture(width, height, depth: 24, bufferFormat);
                _outTexture.filterMode = FilterMode.Point;
                _outTexture.Create();
                _srdOut.texture = _outTexture.GetNativeTexturePtr();
            }

            _srdSideBySide.width = _srdOut.width = (uint)width;
            _srdSideBySide.height = _srdOut.height = (uint)height;

            _srdManager.Session.GenerateTextureAndShaders(ref _srdSideBySide, ref _srdSideBySide, ref _srdOut);

            _leftAndRightToSideBySide.mainTexture = renderTextureL;
            _leftAndRightToSideBySide.SetTexture("_RightTex", renderTextureR);

            _sceneLeft = renderTextureL;
#if !UNITY_EDITOR
            Debug.Log($"[SRD_DIAG] RegisterSourceStereoTextures L={renderTextureL?.name}({renderTextureL?.width}x{renderTextureL?.height}) R={renderTextureR?.name}({renderTextureR?.width}x{renderTextureR?.height}) sbs={_sideBySide?.width}x{_sideBySide?.height} out={_outTexture?.width}x{_outTexture?.height} fmt={bufferFormat} matNull={_leftAndRightToSideBySide == null} shader={_leftAndRightToSideBySide?.shader?.name} supported={_leftAndRightToSideBySide?.shader?.isSupported}");
#endif
            return true;
        }

        public void RenderStereoComposition(RenderTexture backBuffer)
        {
            if (_leftAndRightToSideBySide != null)
            {
                _leftAndRightToSideBySide.SetFloat("_FlipX", FlipRenderTextureX ? 1.0f : 0.0f);
                _leftAndRightToSideBySide.SetFloat("_SwapEyes", SwapEyes ? 1.0f : 0.0f);
            }
            Graphics.Blit(_sceneLeft, _sideBySide, _leftAndRightToSideBySide);
            _srdManager.Session.EndFrame();
            Graphics.Blit(_outTexture, backBuffer);
#if !UNITY_EDITOR
            _diagFrameCount++;
            if (_diagFrameCount == 60 || _diagFrameCount == 120)
            {
                DumpStageDiagnostics(backBuffer);
            }
#endif
        }

#if !UNITY_EDITOR
        private void DumpStageDiagnostics(RenderTexture backBuffer)
        {
            RenderTexture prevActive = RenderTexture.active;
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"[SRD_DIAG] Env frame={Time.frameCount}, diagCount={_diagFrameCount}, backBufferNull={backBuffer == null}, Screen={Screen.width}x{Screen.height}, fullScreen={Screen.fullScreenMode}, quality={QualitySettings.GetQualityLevel()}, colorSpace={QualitySettings.activeColorSpace}, SRDScreenRect={SRDApplicationWindow.SRDScreenRect}, SRDTargetDisplay={SRDApplicationWindow.SRDTargetDisplay}");

                for (int i = 0; i < Display.displays.Length; i++)
                {
                    var d = Display.displays[i];
                    sb.AppendLine($"[SRD_DIAG] Display[{i}]: active={d.active}, rendering={d.renderingWidth}x{d.renderingHeight}, system={d.systemWidth}x{d.systemHeight}");
                }

                string[] shaderNames = { "Custom/LeftAndRightToSideBySide", "uHomography/Homography", "uLowPassFilter/LowPassFilter", "Hidden/BlitCopy" };
                foreach (var sName in shaderNames)
                {
                    var sh = Shader.Find(sName);
                    sb.AppendLine($"[SRD_DIAG] Shader '{sName}': found={sh != null}, isSupported={(sh != null ? sh.isSupported : false)}");
                }

                var cams = Camera.allCameras;
                sb.AppendLine($"[SRD_DIAG] Camera.allCameras count={cams.Length}");
                foreach (var c in cams)
                {
                    sb.AppendLine($"[SRD_DIAG]   Cam '{c.name}': enabled={c.enabled}, targetDisplay={c.targetDisplay}, targetTexture={c.targetTexture?.name ?? "null"}, pixel={c.pixelWidth}x{c.pixelHeight}, cullingMask=0x{c.cullingMask:X8}, clearFlags={c.clearFlags}, pos={c.transform.position}");
                }

                Debug.Log(sb.ToString());

                string scratchDir = @"C:\Users\hongo\.gemini\antigravity\brain\1e2bcc66-ab5b-41c6-8f75-d799268a36ca\scratch";
                InspectTexture("sceneLeft", _sceneLeft, System.IO.Path.Combine(scratchDir, "diag_sceneLeft.png"));
                InspectTexture("sceneRight", _leftAndRightToSideBySide != null ? _leftAndRightToSideBySide.GetTexture("_RightTex") : null, System.IO.Path.Combine(scratchDir, "diag_sceneRight.png"));
                InspectTexture("sideBySide", _sideBySide, System.IO.Path.Combine(scratchDir, "diag_sideBySide.png"));
                InspectTexture("outTexture", _outTexture, System.IO.Path.Combine(scratchDir, "diag_outTexture.png"));
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SRD_DIAG] DumpStageDiagnostics exception: {ex}");
            }
            finally
            {
                RenderTexture.active = prevActive;
            }
        }

        private void InspectTexture(string label, Texture tex, string pngPath)
        {
            if (tex == null)
            {
                Debug.Log($"[SRD_DIAG] InspectTexture '{label}': NULL");
                return;
            }

            const int w = 320;
            const int h = 180;
            RenderTexture tmp = null;
            Texture2D tex2d = null;
            try
            {
                tmp = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(tex, tmp);

                RenderTexture.active = tmp;
                tex2d = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tex2d.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex2d.Apply(false, false);

                var pixels = tex2d.GetPixels();
                int total = pixels.Length;
                int nonBlack = 0;
                float maxR = 0f, maxG = 0f, maxB = 0f;
                double sumR = 0, sumG = 0, sumB = 0;

                for (int i = 0; i < total; i++)
                {
                    var p = pixels[i];
                    if (p.r > 0.004f || p.g > 0.004f || p.b > 0.004f)
                    {
                        nonBlack++;
                    }
                    if (p.r > maxR) maxR = p.r;
                    if (p.g > maxG) maxG = p.g;
                    if (p.b > maxB) maxB = p.b;
                    sumR += p.r;
                    sumG += p.g;
                    sumB += p.b;
                }

                float meanR = (float)(sumR / total);
                float meanG = (float)(sumG / total);
                float meanB = (float)(sumB / total);
                Debug.Log($"[SRD_DIAG] Texture '{label}' ({tex.width}x{tex.height}): nonBlack={nonBlack}/{total} ({(float)nonBlack / total:P2}), maxRGB=({maxR:F3}, {maxG:F3}, {maxB:F3}), meanRGB=({meanR:F4}, {meanG:F4}, {meanB:F4})");

                if (_diagFrameCount == 120)
                {
                    System.IO.File.WriteAllBytes(pngPath, ImageConversion.EncodeToPNG(tex2d));
                    Debug.Log($"[SRD_DIAG] Saved PNG: {pngPath}");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[SRD_DIAG] InspectTexture '{label}' exception: {ex}");
            }
            finally
            {
                if (tex2d != null)
                {
                    UnityEngine.Object.Destroy(tex2d);
                }
                if (tmp != null)
                {
                    RenderTexture.ReleaseTemporary(tmp);
                }
            }
        }
#endif

        public void Start()
        {
            // do nothing
        }

        public void Stop()
        {
            if(_sideBySide != null)
            {
                _sideBySide.Release();
                MonoBehaviour.Destroy(_sideBySide);
            }
            if(_outTexture != null)
            {
                _outTexture.Release();
                MonoBehaviour.Destroy(_outTexture);
            }
        }

        public void Dispose()
        {
            // do nothing
        }

    }

    internal class SRDPassThroughStereoCompositer : ISRDStereoCompositer
    {
        private Texture _leftTexture;
        private Texture _rightTexture;

        public SRDPassThroughStereoCompositer()
        {
        }
        public bool RegisterSourceStereoTextures(Texture renderTextureL, Texture renderTextureR)
        {
            _leftTexture = renderTextureL;
            _rightTexture = renderTextureR;
            return true;
        }

        public void RenderStereoComposition(RenderTexture backBuffer)
        {
            Graphics.Blit(_leftTexture, backBuffer);
        }

        public void Start()
        {
            // do nothing
        }

        public void Stop()
        {
            // do nothing
        }

        public void Dispose()
        {
            // do nothing
        }

    }

}
