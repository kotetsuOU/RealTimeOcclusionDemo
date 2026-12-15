using System.Collections.Generic;
using System.Linq;
using UnityEngine;

#nullable enable

namespace Features.Haptics.Processors
{
    /// <summary>
    /// 各クラスタの法線方向や明示的なデバイス割り当て設定に基づき、
    /// どの AUTD デバイスにどのクラスタの焦点を配信するかを決定する純粋計算クラス。
    /// </summary>
    public static class HAP_DeviceGrouping
    {
        private static readonly List<AUTD3Device> _candidateDevsScratch = new List<AUTD3Device>();

        /// <summary>
        /// クラスタ群と接続デバイス群から、デバイス ID ごとの担当クラスタリストを計算します。
        /// </summary>
        public static Dictionary<int, List<HAP_FociGenerator.ClusterFociData>> CalculateAssignments(
            IReadOnlyList<HAP_FociGenerator.ClusterFociData> clusterData,
            IReadOnlyList<AUTD3Device> connectedDevices,
            bool enableDirectionalGrouping,
            float directionalAngleThreshold,
            HAP_AUTDDebugDisabler? debugDisabler = null)
        {
            var deviceAssignments = new Dictionary<int, List<HAP_FociGenerator.ClusterFociData>>(connectedDevices.Count);
            CalculateAssignmentsInto(
                clusterData,
                connectedDevices,
                enableDirectionalGrouping,
                directionalAngleThreshold,
                deviceAssignments,
                debugDisabler);
            return deviceAssignments;
        }

        /// <summary>
        /// 既存の <paramref name="deviceAssignments"/> を再利用し、GC アロケーションを抑えてデバイス別クラスタ割り当てを計算します。
        /// </summary>
        public static void CalculateAssignmentsInto(
            IReadOnlyList<HAP_FociGenerator.ClusterFociData> clusterData,
            IReadOnlyList<AUTD3Device> connectedDevices,
            bool enableDirectionalGrouping,
            float directionalAngleThreshold,
            Dictionary<int, List<HAP_FociGenerator.ClusterFociData>> deviceAssignments,
            HAP_AUTDDebugDisabler? debugDisabler = null)
        {
            foreach (var kvp in deviceAssignments)
            {
                kvp.Value.Clear();
            }

            for (int i = 0; i < connectedDevices.Count; i++)
            {
                int devId = connectedDevices[i].ID;
                if (!deviceAssignments.ContainsKey(devId))
                {
                    deviceAssignments[devId] = new List<HAP_FociGenerator.ClusterFociData>();
                }
            }

            if (clusterData.Count == 0 || connectedDevices.Count == 0)
            {
                return;
            }

            for (int cIdx = 0; cIdx < clusterData.Count; cIdx++)
            {
                HAP_FociGenerator.ClusterFociData cData = clusterData[cIdx];
                bool hasGroupIndices = cData.AssignedDeviceIndices != null && cData.AssignedDeviceIndices.Count > 0;
                if (cData.AssignedDeviceIndex >= 0 || hasGroupIndices)
                {
                    // 明示的なデバイスインデックス / グループが指定されている場合
                    _candidateDevsScratch.Clear();
                    for (int i = 0; i < connectedDevices.Count; i++)
                    {
                        var dev = connectedDevices[i];
                        if (debugDisabler != null && debugDisabler.IsDisabled(dev.ID)) continue;

                        bool match = (cData.AssignedDeviceIndex >= 0 && (i == cData.AssignedDeviceIndex || dev.ID == cData.AssignedDeviceIndex)) ||
                                     (hasGroupIndices && cData.AssignedDeviceIndices != null && (cData.AssignedDeviceIndices.Contains(i) || cData.AssignedDeviceIndices.Contains(dev.ID)));
                        if (match)
                        {
                            _candidateDevsScratch.Add(dev);
                        }
                    }

                    if (_candidateDevsScratch.Count > 0)
                    {
                        if (enableDirectionalGrouping)
                        {
                            AssignDevicesByDirection(_candidateDevsScratch, cData, directionalAngleThreshold, deviceAssignments, debugDisabler);
                        }
                        else
                        {
                            for (int i = 0; i < _candidateDevsScratch.Count; i++)
                            {
                                deviceAssignments[_candidateDevsScratch[i].ID].Add(cData);
                            }
                        }
                    }
                    continue;
                }

                // 明示的指定がない場合: Directional Grouping に基づき閾値以内のデバイスのみへ割り当て
                if (enableDirectionalGrouping)
                {
                    AssignDevicesByDirection(connectedDevices, cData, directionalAngleThreshold, deviceAssignments, debugDisabler);
                }
                else
                {
                    for (int i = 0; i < connectedDevices.Count; i++)
                    {
                        AUTD3Device dev = connectedDevices[i];
                        if (debugDisabler != null && debugDisabler.IsDisabled(dev.ID)) continue;
                        deviceAssignments[dev.ID].Add(cData);
                    }
                }
            }
        }

        /// <summary>
        /// 許容角度閾値 (<paramref name="directionalAngleThreshold"/>) 以内のデバイスのみへクラスタを割り当てます。
        /// すべてのデバイスが閾値を超える場合は、どのデバイスにも割り当てません（出力しない）。
        /// </summary>
        private static void AssignDevicesByDirection(
            IReadOnlyList<AUTD3Device> devices,
            HAP_FociGenerator.ClusterFociData cData,
            float directionalAngleThreshold,
            Dictionary<int, List<HAP_FociGenerator.ClusterFociData>> deviceAssignments,
            HAP_AUTDDebugDisabler? debugDisabler)
        {
            for (int i = 0; i < devices.Count; i++)
            {
                AUTD3Device dev = devices[i];
                if (debugDisabler != null && debugDisabler.IsDisabled(dev.ID)) continue;

                Vector3 devForward = Features.Haptics.Hardware.HAP_DeviceOrientationHelper.GetAdjustedForward(dev);
                float angle = Vector3.Angle(devForward, -cData.Cluster.Normal);
                if (angle <= directionalAngleThreshold)
                {
                    deviceAssignments[dev.ID].Add(cData);
                }
            }
        }
    }
}
