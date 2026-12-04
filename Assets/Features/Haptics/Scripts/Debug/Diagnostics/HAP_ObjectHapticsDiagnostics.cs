using UnityEngine;
using System.Text;
using System.Collections.Generic;
using Core.Logging;
using Features.Haptics.Hardware;
using Features.Haptics.Processors;

#nullable enable

namespace Features.Haptics.Debug
{
    /// <summary>
    /// HAP_BaseObjectHapticsController 派生クラス（FoxBody, FoxFoot 等）の
    /// HCD衝突判定・クラスタ追跡・各部位の近接接触状態およびAUTD状態の診断レポート生成とログ出力を担当するヘルパークラス。
    /// コントローラー本体の神クラス化を防ぐため、診断文字列生成ロジックを分離しています。
    /// </summary>
    public static class HAP_ObjectHapticsDiagnostics
    {
        /// <summary>
        /// 指定されたオブジェクト触覚コントローラーの現在状態（AUTD, HCD, 点群, メッシュ, 各部位接触距離）を
        /// 整形された診断テキストとして組み立てて返します。
        /// </summary>
        public static string BuildReport(HAP_BaseObjectHapticsController controller)
        {
            if (controller == null) return "Controller is NULL";

            var autdController = controller.autdController;
            HCD_Pipeline? pipeline = autdController != null ? autdController.hcdPipeline : null;
            if (pipeline == null) pipeline = HCD_Pipeline.Instance ?? Object.FindAnyObjectByType<HCD_Pipeline>();

            string hcdModeStr = "None";
            string meshDetailStr = "None";
            string boundsDetailStr = "";
            int clusterCount = 0;
            int activeClusterCount = 0;

            if (pipeline != null && pipeline.distanceProcessor != null)
            {
                var dp = pipeline.distanceProcessor;
                hcdModeStr = dp.detectionMode.ToString();
                if (dp.targetSkinnedMeshes != null && dp.targetSkinnedMeshes.Length > 0)
                {
                    var names = new List<string>();
                    foreach (var m in dp.targetSkinnedMeshes) if (m != null) names.Add(m.name);
                    meshDetailStr = $"{names.Count} mesh(es) [{string.Join(", ", names)}]";
                }
                else if (dp.targetMeshFilters != null && dp.targetMeshFilters.Length > 0)
                {
                    var names = new List<string>();
                    foreach (var m in dp.targetMeshFilters) if (m != null) names.Add(m.name);
                    meshDetailStr = $"{names.Count} mesh(es) [{string.Join(", ", names)}]";
                }
                else
                {
                    meshDetailStr = "0 meshes (未設定/空)";
                }

                var b = dp.MeshBounds;
                boundsDetailStr = $"  [MeshDetail] Verts={dp.BakedVerticesCount}, Tris={dp.BakedTrianglesCount}, BoundsCenter={b.center:F3}, BoundsSize={b.size:F3}, DistanceMode={dp.distanceMode}, SurfThresh={dp.surfaceDistanceThreshold:F3}m, BackThresh={dp.backfaceDistanceThreshold:F3}m";

                var clusters = pipeline.GetTrackedClusters();
                if (clusters != null)
                {
                    clusterCount = clusters.Count;
                    foreach (var c in clusters)
                    {
                        if (c.IsAlive && c.Force > 0.01f) activeClusterCount++;
                    }
                }
            }

            int globalPointCount = RsGlobalPointCloudManager.Instance != null ? RsGlobalPointCloudManager.Instance.CurrentTotalCount : -1;

            string backendName = autdController?.hardwareController?.Backend?.BackendName ?? "None";
            bool enableDirGrouping = autdController != null && autdController.enableDirectionalGrouping;
            float angleThreshold = autdController != null ? autdController.directionalAngleThreshold : 0f;
            var connectedDevices = autdController?.hardwareController?.ConnectedDevices;

            string autdState = autdController != null
                ? $"SourceMode={autdController.sourceMode}, Connected={autdController.hardwareController?.IsConnected}, Bypass={autdController.bypassHaptics}, Intensity={autdController.focusIntensityPascal}Pa"
                : "AUTDController is NULL";

            var sb = new StringBuilder();
            sb.AppendLine($"[{controller.GetType().Name}] === 触覚診断レポート (Frame: {Time.frameCount}) ===");
            sb.AppendLine($"  [AUTD] {autdState}");
            AppendGroupingSummary(sb, controller, autdController, backendName, enableDirGrouping, angleThreshold, connectedDevices);
            sb.AppendLine($"  [PointCloud] RealSense GlobalPoints = {globalPointCount}");
            sb.AppendLine($"  [HCD] DetectionMode={hcdModeStr}, TargetMeshes={meshDetailStr}, TrackedClusters={clusterCount} (Active: {activeClusterCount})");
            if (!string.IsNullOrEmpty(boundsDetailStr))
            {
                sb.AppendLine(boundsDetailStr);
            }
            sb.AppendLine($"  [Settings] onlyTargetHandContact={controller.onlyTargetHandContact}, threshold={controller.handContactThreshold:F3}m, disableWhenInAir={controller.disableWhenInAir}");

            var clustersList = pipeline?.GetTrackedClusters();

            foreach (var info in controller.TargetInfos)
            {
                if (info.Transform == null) continue;
                AppendTargetPartLine(sb, controller, info, clustersList, connectedDevices, enableDirGrouping, angleThreshold);
            }

            return sb.ToString();
        }

        private static void AppendGroupingSummary(
            StringBuilder sb,
            HAP_BaseObjectHapticsController controller,
            HAP_AUTDHapticsController? autdController,
            string backendName,
            bool enableDirGrouping,
            float angleThreshold,
            IReadOnlyList<AUTD3Device>? connectedDevices)
        {
            sb.Append($"  [Grouping] Backend={backendName}, EnableDirectionalGrouping={enableDirGrouping}, AngleThreshold={angleThreshold:F1}deg");
            if (connectedDevices == null || connectedDevices.Count == 0)
            {
                sb.AppendLine(", Devices=[]");
                return;
            }

            HAP_AUTDDebugDisabler? debugDisabler = autdController != null
                ? (autdController.debugDisabler
                   ?? autdController.GetComponent<HAP_AUTDDebugDisabler>()
                   ?? autdController.GetComponentInChildren<HAP_AUTDDebugDisabler>())
                : null;

            Dictionary<int, List<HAP_FociGenerator.ClusterFociData>>? assignments = null;
            int targetClusterCount = 0;
            if (autdController != null)
            {
                var fociTargets = controller.GetHapticsTargets(autdController.focusIntensityPascal, Vector3.zero);
                targetClusterCount = fociTargets.Count;
                assignments = HAP_DeviceGrouping.CalculateAssignments(
                    fociTargets, connectedDevices, enableDirGrouping, angleThreshold, debugDisabler);
            }

            sb.Append($", FociClusters={targetClusterCount}, Devices=[");
            for (int d = 0; d < connectedDevices.Count; d++)
            {
                if (d > 0) sb.Append(", ");
                var dev = connectedDevices[d];
                Vector3 fwd = HAP_DeviceOrientationHelper.GetAdjustedForward(dev);
                bool isDisabled = debugDisabler != null && debugDisabler.IsDisabled(dev.ID);
                int assignedCount = (assignments != null && assignments.TryGetValue(dev.ID, out var list)) ? list.Count : 0;
                sb.Append($"ID{dev.ID}:fwd={fwd:F2},assigned={assignedCount}{(isDisabled ? ",DISABLED" : "")}");
            }
            sb.AppendLine("]");
        }

        private static void AppendTargetPartLine(
            StringBuilder sb,
            HAP_BaseObjectHapticsController controller,
            HapticsTargetInfo info,
            IReadOnlyList<TrackedCluster>? clustersList,
            IReadOnlyList<AUTD3Device>? connectedDevices,
            bool enableDirGrouping,
            float angleThreshold)
        {
            Vector3 pos = info.Transform.position + info.Offset;
            float thresh = info.HandContactThreshold > 0f ? info.HandContactThreshold : controller.handContactThreshold;
            bool active = controller.IsTargetActive(info);

            HAP_TargetContactEvaluator.TryGetClosestClusterContact(clustersList, pos, out _, out float closestDist);

            string distStr = closestDist < 10f ? $"{closestDist:F3}m" : "N/A";
            string reason = "";
            if (!info.IsEnabled) reason = " (Toggle OFF)";
            else if (!active)
            {
                if (controller.onlyTargetHandContact && closestDist > thresh)
                {
                    reason = $" (手の距離 {distStr} > 閾値 {thresh:F3}m)";
                }
                else if (info.ShouldApplyAirborneCheck && controller.disableWhenInAir)
                {
                    reason = " (空中判定により除外)";
                }
            }

            string angleInfo = BuildDeviceAngleSummary(info, connectedDevices, enableDirGrouping, angleThreshold);
            sb.AppendLine($"  • 部位 '{info.Name}': Active={active}, Pos={pos:F2}, TouchDir={info.TouchDirection:F2}{angleInfo}, 接触閾値={thresh:F3}m, 手との最近接距離={distStr}{reason}");
        }

        private static string BuildDeviceAngleSummary(
            HapticsTargetInfo info,
            IReadOnlyList<AUTD3Device>? connectedDevices,
            bool enableDirGrouping,
            float angleThreshold)
        {
            if (connectedDevices == null || connectedDevices.Count == 0) return "";

            var angleSb = new StringBuilder(", Angles=[");
            bool hasValidTouchDir = info.TouchDirection.sqrMagnitude > 1e-6f;
            Vector3 targetNegNormal = hasValidTouchDir ? -info.TouchDirection.normalized : Vector3.zero;
            for (int d = 0; d < connectedDevices.Count; d++)
            {
                if (d > 0) angleSb.Append(", ");
                var dev = connectedDevices[d];
                if (!hasValidTouchDir)
                {
                    angleSb.Append($"ID{dev.ID}:N/A");
                    continue;
                }

                Vector3 fwd = HAP_DeviceOrientationHelper.GetAdjustedForward(dev);
                float angle = Vector3.Angle(fwd, targetNegNormal);
                string status = !enableDirGrouping || angle <= angleThreshold ? "OK" : "NG";
                angleSb.Append($"ID{dev.ID}:{angle:F1}°({status})");
            }
            angleSb.Append(']');
            return angleSb.ToString();
        }

        /// <summary>
        /// 診断レポートを構築し、AppLogger 経由でコンソールへ出力します。
        /// </summary>
        public static void LogDiagnostics(HAP_BaseObjectHapticsController controller, string logTag = "HAP_ObjectHaptics")
        {
            if (controller == null) return;
            string report = BuildReport(controller);
            AppLogger.Log(controller, logTag, report);
        }
    }
}
