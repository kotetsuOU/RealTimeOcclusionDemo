#if AUTD3_SDK_CURRENT
using System;
using System.Collections.Generic;
using System.Linq;
using Features.Haptics.Core;
using Features.Haptics.Debug;
using Features.Haptics.Processors;
using AUTD3;

#nullable enable

namespace Features.Haptics.Backends.Current
{
    /// <summary>
    /// Current SDK (autd3-sdk v0.14.1) における指向性グルーピングおよび明示的デバイス割り当てに基づき、
    /// デバイスごとの <see cref="TransducerMask"/> と <see cref="Command.Each"/> を用いて
    /// 複数グループ・停止デバイス混在コマンドを構築する専任ビルダー。
    /// </summary>
    internal sealed class HAP_CurrentGroupingCommandBuilder
    {
        public delegate HAP_CurrentPatternBuilder.BuiltCommand SingleGroupBuildFunc(
            Geometry geometry,
            float soundSpeed,
            Length wavelength,
            List<HAP_FociGenerator.ClusterFociData> clusterList,
            HoloAlgorithm holoAlgorithm,
            float focusIntensityPascal,
            uint gspatRepeat,
            TransducerMask mask);

        /// <summary>
        /// 指向性グルーピング／明示的割り当てに従ってデバイス別コマンドを構築します。
        /// </summary>
        public HAP_CurrentPatternBuilder.BuiltCommand Build(
            Geometry geometry,
            float soundSpeed,
            Length wavelength,
            List<HAP_FociGenerator.ClusterFociData> clusterList,
            List<AUTD3Device> orderedDevices,
            int deviceCount,
            HoloAlgorithm holoAlgorithm,
            bool enableDirectionalGrouping,
            float directionalAngleThreshold,
            float focusIntensityPascal,
            HAP_AUTDDebugDisabler? debugDisabler,
            uint gspatRepeat,
            SingleGroupBuildFunc buildSingleGroup)
        {
            var assignments = HAP_DeviceGrouping.CalculateAssignments(
                clusterList,
                orderedDevices,
                enableDirectionalGrouping,
                directionalAngleThreshold,
                debugDisabler);

            if (deviceCount == 0)
            {
                return HAP_CurrentPatternBuilder.CreateNullCommand(geometry);
            }

            var (groups, unassignedDeviceIndices) = GroupDevicesByAssignedClusters(
                orderedDevices, deviceCount, assignments, debugDisabler);

            if (groups.Count == 0)
            {
                return HAP_CurrentPatternBuilder.CreateNullCommand(geometry);
            }

            // 全デバイスが同一グループで停止デバイスもない場合は Command.Each ラップを省略
            if (groups.Count == 1 && unassignedDeviceIndices.Count == 0)
            {
                return buildSingleGroup(
                    geometry, soundSpeed, wavelength, groups[0].Clusters, holoAlgorithm,
                    focusIntensityPascal, gspatRepeat, TransducerMask.AllEnabled);
            }

            var owned = new List<HAP_CurrentPatternBuilder.BuiltCommand>(groups.Count + 1);
            try
            {
                var perDeviceCommands = new ICommand[deviceCount];
                bool anyStreaming = false;

                for (int g = 0; g < groups.Count; g++)
                {
                    var group = groups[g];
                    TransducerMask mask = BuildGroupTransducerMask(geometry, deviceCount, group.DeviceIndices);
                    HAP_CurrentPatternBuilder.BuiltCommand groupBuilt = buildSingleGroup(
                        geometry, soundSpeed, wavelength, group.Clusters, holoAlgorithm,
                        focusIntensityPascal, gspatRepeat, mask);
                    owned.Add(groupBuilt);
                    if (groupBuilt.UseStreaming) anyStreaming = true;

                    for (int k = 0; k < group.DeviceIndices.Count; k++)
                    {
                        perDeviceCommands[group.DeviceIndices[k]] = groupBuilt.Command;
                    }
                }

                HAP_CurrentPatternBuilder.BuiltCommand? nullBuilt = null;
                if (unassignedDeviceIndices.Count > 0 || deviceCount < geometry.NumDevices)
                {
                    nullBuilt = HAP_CurrentPatternBuilder.CreateNullCommand(geometry);
                    owned.Add(nullBuilt);
                    for (int i = 0; i < unassignedDeviceIndices.Count; i++)
                    {
                        perDeviceCommands[unassignedDeviceIndices[i]] = nullBuilt.Command;
                    }
                }

                ICommand fallback = nullBuilt != null ? nullBuilt.Command : perDeviceCommands[0];
                ICommand combined = Command.Each(dev =>
                    dev.Idx >= 0 && dev.Idx < perDeviceCommands.Length ? perDeviceCommands[dev.Idx] : fallback);

                return new HAP_CurrentPatternBuilder.BuiltCommand(combined, anyStreaming, owned.ToArray());
            }
            catch
            {
                HAP_CurrentPatternBuilder.DisposeAll(owned);
                throw;
            }
        }

        private static (List<(List<HAP_FociGenerator.ClusterFociData> Clusters, List<int> DeviceIndices)> Groups, List<int> UnassignedIndices)
            GroupDevicesByAssignedClusters(
                List<AUTD3Device> orderedDevices,
                int deviceCount,
                Dictionary<int, List<HAP_FociGenerator.ClusterFociData>> assignments,
                HAP_AUTDDebugDisabler? debugDisabler)
        {
            var groups = new List<(List<HAP_FociGenerator.ClusterFociData> Clusters, List<int> DeviceIndices)>();
            var unassigned = new List<int>();

            for (int i = 0; i < deviceCount; i++)
            {
                int devId = orderedDevices[i].ID;
                bool isDisabled = debugDisabler != null && debugDisabler.IsDisabled(devId);
                if (isDisabled || !assignments.TryGetValue(devId, out var assigned) || assigned.Count == 0)
                {
                    unassigned.Add(i);
                    continue;
                }

                int existingIdx = -1;
                for (int g = 0; g < groups.Count; g++)
                {
                    if (groups[g].Clusters.SequenceEqual(assigned))
                    {
                        existingIdx = g;
                        break;
                    }
                }

                if (existingIdx >= 0)
                {
                    groups[existingIdx].DeviceIndices.Add(i);
                }
                else
                {
                    groups.Add((assigned, new List<int> { i }));
                }
            }

            return (groups, unassigned);
        }

        private static TransducerMask BuildGroupTransducerMask(Geometry geometry, int deviceCount, List<int> activeDeviceIndices)
        {
            bool[][] mask = geometry.OutputMaskBuffer();
            for (int i = 0; i < mask.Length; i++)
            {
                Array.Fill(mask[i], false);
            }

            for (int i = 0; i < activeDeviceIndices.Count; i++)
            {
                int idx = activeDeviceIndices[i];
                if (idx >= 0 && idx < mask.Length && idx < deviceCount)
                {
                    Array.Fill(mask[idx], true);
                }
            }

            return TransducerMask.Masked(mask);
        }
    }
}
#endif

