#if AUTD3_SDK_CURRENT
using System;
using System.Collections.Generic;
using System.Linq;
using Features.Haptics.Core;
using Features.Haptics.Debug;
using Features.Haptics.Processors;
using AUTD3;
using static AUTD3.Units;

#nullable enable

namespace Features.Haptics.Backends.Current
{
    /// <summary>
    /// autd3-sdk (v0.14.1 / Current SDK) におけるホログラフィ (Holo) および時空間変調 (STM)
    /// のコマンド構築とネイティブバッファ寿命管理を統括するビルダー。
    /// 単一パターンの構築は <see cref="HAP_CurrentHoloBuilder"/> / <see cref="HAP_CurrentSTMBuilder"/>、
    /// 指向性グルーピングおよび複数グループ分割は <see cref="HAP_CurrentGroupingCommandBuilder"/> へ委譲します。
    /// </summary>
    public class HAP_CurrentPatternBuilder
    {
        /// <summary>
        /// 送信対象の <see cref="ICommand"/> と、それが参照するネイティブバッファ群（<see cref="PhaseBuffer"/> / <see cref="IntensityBuffer"/>）
        /// の寿命をまとめて管理するコンテナ。送信完了後に確実に <see cref="Dispose"/> してください。
        /// </summary>
        public sealed class BuiltCommand : IDisposable
        {
            private readonly IDisposable[] _ownedDisposables;
            private bool _disposed;

            public ICommand Command { get; }
            public bool UseStreaming { get; }

            public BuiltCommand(ICommand command, bool useStreaming, params IDisposable[] ownedDisposables)
            {
                Command = command;
                UseStreaming = useStreaming;
                _ownedDisposables = ownedDisposables ?? Array.Empty<IDisposable>();
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;

                for (int i = 0; i < _ownedDisposables.Length; i++)
                {
                    try
                    {
                        _ownedDisposables[i]?.Dispose();
                    }
                    catch
                    {
                        // 破棄時の二次例外は握りつぶして残りのバッファも確実に解放する
                    }
                }
            }
        }

        private readonly HAP_CurrentHoloBuilder _holoBuilder = new HAP_CurrentHoloBuilder();
        private readonly HAP_CurrentSTMBuilder _stmBuilder = new HAP_CurrentSTMBuilder();
        private readonly HAP_CurrentGroupingCommandBuilder _groupingBuilder = new HAP_CurrentGroupingCommandBuilder();

        /// <summary>
        /// 焦点クラスタデータ群からホログラフィパターンまたは STM コマンドを計算して返します。
        /// 返却された <see cref="BuiltCommand"/> は送信完了後に呼び出し側で <see cref="BuiltCommand.Dispose"/> してください。
        /// </summary>
        public BuiltCommand BuildPatterns(
            Geometry geometry,
            float soundSpeed,
            IReadOnlyList<HAP_FociGenerator.ClusterFociData> clusterData,
            IReadOnlyList<AUTD3Device> connectedDevices,
            HoloAlgorithm holoAlgorithm,
            bool enableDirectionalGrouping,
            float directionalAngleThreshold,
            float focusIntensityPascal,
            HAP_AUTDDebugDisabler? debugDisabler = null,
            uint gspatRepeat = 20)
        {
            var clusterList = clusterData.ToList();
            Length wavelength = Pattern.Wavelength(soundSpeed * m / s);
            var orderedDevices = connectedDevices != null
                ? connectedDevices.OrderBy(d => d.ID).ToList()
                : new List<AUTD3Device>();
            int deviceCount = Math.Min(geometry.NumDevices, orderedDevices.Count);

            bool hasExplicit = clusterList.Any(c =>
                c.AssignedDeviceIndex >= 0 || (c.AssignedDeviceIndices != null && c.AssignedDeviceIndices.Count > 0));

            if (!hasExplicit && !enableDirectionalGrouping)
            {
                return BuildUniformPatterns(
                    geometry,
                    soundSpeed,
                    wavelength,
                    clusterList,
                    orderedDevices,
                    deviceCount,
                    holoAlgorithm,
                    focusIntensityPascal,
                    debugDisabler,
                    gspatRepeat);
            }

            return _groupingBuilder.Build(
                geometry,
                soundSpeed,
                wavelength,
                clusterList,
                orderedDevices,
                deviceCount,
                holoAlgorithm,
                enableDirectionalGrouping,
                directionalAngleThreshold,
                focusIntensityPascal,
                debugDisabler,
                gspatRepeat,
                BuildSingleGroupCommand);
        }

        private BuiltCommand BuildUniformPatterns(
            Geometry geometry,
            float soundSpeed,
            Length wavelength,
            List<HAP_FociGenerator.ClusterFociData> clusterList,
            List<AUTD3Device> orderedDevices,
            int deviceCount,
            HoloAlgorithm holoAlgorithm,
            float focusIntensityPascal,
            HAP_AUTDDebugDisabler? debugDisabler,
            uint gspatRepeat)
        {
            int disabledCount = 0;
            if (debugDisabler != null)
            {
                for (int i = 0; i < deviceCount; i++)
                {
                    if (debugDisabler.IsDisabled(orderedDevices[i].ID))
                    {
                        disabledCount++;
                    }
                }
            }

            if (disabledCount == 0)
            {
                return BuildSingleGroupCommand(
                    geometry, soundSpeed, wavelength, clusterList, holoAlgorithm, focusIntensityPascal, gspatRepeat, TransducerMask.AllEnabled);
            }

            if (disabledCount >= deviceCount)
            {
                return CreateNullCommand(geometry);
            }

            // FociSTM は TransducerMask を受け取らないため、一部デバイス無効時は Command.Each で Null と切り分ける
            bool useSTM = clusterList.Any(c => c.UseSTM && c.STMFrames != null && c.STMFrames.Count > 1);
            bool isFociStm = useSTM && !(clusterList.Any(c => c.IsGainSTM) && holoAlgorithm == HoloAlgorithm.GSPAT);
            if (isFociStm)
            {
                var owned = new List<BuiltCommand>(2);
                try
                {
                    BuiltCommand activeBuilt = _stmBuilder.Build(
                        geometry, soundSpeed, wavelength, clusterList, holoAlgorithm, focusIntensityPascal, gspatRepeat, TransducerMask.AllEnabled);
                    owned.Add(activeBuilt);

                    BuiltCommand nullBuilt = CreateNullCommand(geometry);
                    owned.Add(nullBuilt);

                    var perDeviceCommands = new ICommand[deviceCount];
                    for (int i = 0; i < deviceCount; i++)
                    {
                        bool isDisabled = debugDisabler!.IsDisabled(orderedDevices[i].ID);
                        perDeviceCommands[i] = isDisabled ? nullBuilt.Command : activeBuilt.Command;
                    }

                    ICommand combined = Command.Each(dev =>
                        dev.Idx >= 0 && dev.Idx < perDeviceCommands.Length ? perDeviceCommands[dev.Idx] : nullBuilt.Command);

                    return new BuiltCommand(combined, activeBuilt.UseStreaming, owned.ToArray());
                }
                catch
                {
                    DisposeAll(owned);
                    throw;
                }
            }

            TransducerMask mask = BuildTransducerMask(geometry, orderedDevices, debugDisabler);
            return BuildSingleGroupCommand(
                geometry, soundSpeed, wavelength, clusterList, holoAlgorithm, focusIntensityPascal, gspatRepeat, mask);
        }

        private BuiltCommand BuildSingleGroupCommand(
            Geometry geometry,
            float soundSpeed,
            Length wavelength,
            List<HAP_FociGenerator.ClusterFociData> clusterList,
            HoloAlgorithm holoAlgorithm,
            float focusIntensityPascal,
            uint gspatRepeat,
            TransducerMask mask)
        {
            bool useSTM = clusterList.Any(c => c.UseSTM && c.STMFrames != null && c.STMFrames.Count > 1);
            if (useSTM)
            {
                return _stmBuilder.Build(geometry, soundSpeed, wavelength, clusterList, holoAlgorithm, focusIntensityPascal, gspatRepeat, mask);
            }

            return _holoBuilder.Build(geometry, wavelength, clusterList, holoAlgorithm, focusIntensityPascal, gspatRepeat, mask);
        }

        internal static BuiltCommand CreateNullCommand(Geometry geometry)
        {
            PhaseBuffer zeroPhases = geometry.PhaseBuffer();
            try
            {
                return new BuiltCommand(new Pattern(zeroPhases, Intensity.Min), useStreaming: false, zeroPhases);
            }
            catch
            {
                zeroPhases.Dispose();
                throw;
            }
        }

        internal static void DisposeAll(List<BuiltCommand> builtCommands)
        {
            for (int i = 0; i < builtCommands.Count; i++)
            {
                try
                {
                    builtCommands[i]?.Dispose();
                }
                catch
                {
                    // 二次例外を無視して残りの解放を継続
                }
            }
        }

        /// <summary>
        /// <see cref="HAP_AUTDDebugDisabler"/> の設定に基づき、無効化されたデバイスの全振動子を停止するマスクを構築します。
        /// 全デバイス有効時はアロケーションを行わず <see cref="TransducerMask.AllEnabled"/> を返します。
        /// </summary>
        private static TransducerMask BuildTransducerMask(
            Geometry geometry,
            IReadOnlyList<AUTD3Device> orderedDevices,
            HAP_AUTDDebugDisabler? debugDisabler)
        {
            if (debugDisabler == null || orderedDevices == null || orderedDevices.Count == 0)
            {
                return TransducerMask.AllEnabled;
            }

            int deviceCount = Math.Min(geometry.NumDevices, orderedDevices.Count);
            bool hasDisabled = false;
            for (int i = 0; i < deviceCount; i++)
            {
                if (debugDisabler.IsDisabled(orderedDevices[i].ID))
                {
                    hasDisabled = true;
                    break;
                }
            }

            if (!hasDisabled)
            {
                return TransducerMask.AllEnabled;
            }

            bool[][] mask = geometry.OutputMaskBuffer();
            for (int i = 0; i < deviceCount; i++)
            {
                if (debugDisabler.IsDisabled(orderedDevices[i].ID))
                {
                    Array.Fill(mask[i], false);
                }
            }

            return TransducerMask.Masked(mask);
        }
    }
}
#endif
