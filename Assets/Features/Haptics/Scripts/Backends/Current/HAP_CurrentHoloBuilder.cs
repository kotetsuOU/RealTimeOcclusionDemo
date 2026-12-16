#if AUTD3_SDK_CURRENT
using System;
using System.Collections.Generic;
using UnityEngine;
using Features.Haptics.Core;
using Features.Haptics.Processors;
using AUTD3;
using AUTD3.Holo;

#nullable enable

namespace Features.Haptics.Backends.Current
{
    /// <summary>
    /// autd3-sdk (v0.14.1 / Current SDK) における静的超音波ホログラフィ (Naive / GSPAT) パターンの構築を担当する専任ビルダー。
    /// </summary>
    public class HAP_CurrentHoloBuilder
    {
        private readonly List<AmplitudeTarget> _mergedFociBuffer = new List<AmplitudeTarget>();
        private AmplitudeTarget[] _mergedFociArray = Array.Empty<AmplitudeTarget>();

        /// <summary>
        /// クラスタ焦点データからホログラフィパターンを計算し、バッファを所有する <see cref="HAP_CurrentPatternBuilder.BuiltCommand"/> を返します。
        /// </summary>
        public HAP_CurrentPatternBuilder.BuiltCommand Build(
            Geometry geometry,
            Length wavelength,
            List<HAP_FociGenerator.ClusterFociData> clusterList,
            HoloAlgorithm holoAlgorithm,
            float focusIntensityPascal,
            uint gspatRepeat,
            TransducerMask transducerMask)
        {
            _mergedFociBuffer.Clear();
            for (int i = 0; i < clusterList.Count; i++)
            {
                HAP_FociGenerator.ClusterFociData cData = clusterList[i];
                if (cData.SequentialFoci.Count > 0)
                {
                    for (int j = 0; j < cData.SequentialFoci.Count; j++)
                    {
                        HAP_FocusPoint sf = cData.SequentialFoci[j];
                        _mergedFociBuffer.Add(new AmplitudeTarget(sf.Position, Amplitude.FromPascal(sf.Pascal)));
                    }
                }
                else if (cData.STMFrames != null && cData.STMFrames.Count > 0 && cData.STMFrames[0].Count > 0)
                {
                    float forceAmp = focusIntensityPascal * cData.Cluster.Force;
                    List<Vector3> firstFrame = cData.STMFrames[0];
                    for (int j = 0; j < firstFrame.Count; j++)
                    {
                        _mergedFociBuffer.Add(new AmplitudeTarget(firstFrame[j], Amplitude.FromPascal(forceAmp)));
                    }
                }
            }

            if (_mergedFociBuffer.Count == 0)
            {
                _mergedFociBuffer.Add(new AmplitudeTarget(Vector3.zero, Amplitude.FromPascal(0f)));
            }

            if (_mergedFociArray.Length != _mergedFociBuffer.Count)
            {
                _mergedFociArray = new AmplitudeTarget[_mergedFociBuffer.Count];
            }
            _mergedFociBuffer.CopyTo(_mergedFociArray, 0);

            var phases = geometry.PhaseBuffer();
            var intensities = geometry.IntensityBuffer();
            try
            {
                if (holoAlgorithm == HoloAlgorithm.GSPAT)
                {
                    Holo.Gspat(
                        geometry,
                        _mergedFociArray,
                        wavelength,
                        new GspatOption { Repeat = gspatRepeat, Mask = transducerMask },
                        phases,
                        intensities);
                }
                else
                {
                    Holo.Naive(
                        geometry,
                        _mergedFociArray,
                        wavelength,
                        new NaiveOption { Mask = transducerMask },
                        phases,
                        intensities);
                }

                return new HAP_CurrentPatternBuilder.BuiltCommand(
                    new Pattern(phases, intensities),
                    useStreaming: false,
                    phases,
                    intensities);
            }
            catch
            {
                phases.Dispose();
                intensities.Dispose();
                throw;
            }
        }
    }
}
#endif
