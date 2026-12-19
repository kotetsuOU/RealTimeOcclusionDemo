# -*- coding: utf-8 -*-
"""
ExportRenderDocTimings.py

RenderDoc (.rdc) キャプチャから EventGPUDuration (D3D11 パス/カーネル別 GPU 処理時間) を
ウォームアップ付き複数回計測の中央値として抽出し、DXBC シェーダリソース（UAV/SRV）リフレクションから
Release ビルドでも Compute Shader カーネル名（ComputeOcclusion 等）を自動識別して
CSV および日本語レポート TXT へ出力するスクリプト。

使い方:
  1. ProfileWithRenderDoc.ps1 -Action Analyze / -AutoExport 経由（拡張機能による自動実行）
  2. qrenderdoc.exe の Window -> Python Shell -> Run Script から直接実行
"""

from collections import defaultdict
import csv
import datetime
import glob
import os
import statistics

try:
    import renderdoc as rd
except ImportError:
    rd = None


# 1フレームあたりの測定精度を高めるため、ウォームアップ1回 + 計測3回の中央値を採用
WARMUP_REPLAY_PASSES = 1
MEASURE_REPLAY_PASSES = 3

ACTION_WORK_MASK = 0
if rd is not None:
    ACTION_WORK_MASK = (
        int(rd.ActionFlags.Drawcall)
        | int(rd.ActionFlags.Dispatch)
        | int(rd.ActionFlags.Clear)
        | int(rd.ActionFlags.Copy)
        | int(rd.ActionFlags.Resolve)
        | int(rd.ActionFlags.Present)
    )
    if hasattr(rd.ActionFlags, "MeshDispatch"):
        ACTION_WORK_MASK |= int(rd.ActionFlags.MeshDispatch)


def _is_result_ok(res):
    if hasattr(res, "OK"):
        return bool(res.OK())
    if rd is not None and hasattr(rd, "ResultCode"):
        return res == rd.ResultCode.Succeeded
    return bool(res)


def _counter_unit_to_ms_scale(unit):
    if rd is None:
        return 1000.0
    cu = rd.CounterUnit
    if unit == cu.Seconds:
        return 1000.0
    if unit == cu.Milliseconds:
        return 1.0
    if unit == cu.Microseconds:
        return 0.001
    if unit == cu.Nanoseconds:
        return 1e-6
    return 1000.0


def _read_counter_value(res, desc):
    if rd is not None and desc.resultType == rd.CompType.Float:
        return float(res.value.d) if desc.resultByteWidth == 8 else float(res.value.f)
    if rd is not None and desc.resultType == rd.CompType.UInt:
        return float(res.value.u64) if desc.resultByteWidth == 8 else float(res.value.u32)
    if rd is not None and desc.resultType == rd.CompType.SInt:
        return float(res.value.s64) if desc.resultByteWidth == 8 else float(res.value.s32)
    return float(res.value.d) if desc.resultByteWidth == 8 else float(res.value.f)


def _action_type_label(flags):
    if rd is None:
        return "Other"
    f = int(flags)
    if hasattr(rd.ActionFlags, "MeshDispatch") and (f & int(rd.ActionFlags.MeshDispatch)):
        return "MeshDispatch"
    if f & int(rd.ActionFlags.Dispatch):
        return "Dispatch"
    if f & int(rd.ActionFlags.Drawcall):
        return "Drawcall"
    if f & int(rd.ActionFlags.Clear):
        return "Clear"
    if f & int(rd.ActionFlags.Copy):
        return "Copy"
    if f & int(rd.ActionFlags.Resolve):
        return "Resolve"
    if f & int(rd.ActionFlags.Present):
        return "Present"
    return "Other"


def _detect_compute_kernel(cs_entry, srv_names, uav_names, dispatch_dim, tg_dim, prev_kernel=""):
    if cs_entry and cs_entry != "main":
        return cs_entry

    uav_set = set(uav_names)
    srv_set = set(srv_names)

    # --- Development Build / 変数名が残っている場合の厳密判定 ---
    if "_SceneStatsCounter_RW" in uav_set:
        if "_StaticMeshCounter_RW" in uav_set or dispatch_dim == (1, 1, 1):
            return "ClearSceneStatsCounter"
        return "CountSceneStats"

    if "_StaticMeshCounter_RW" in uav_set:
        if "_VirtualDepthMap" in srv_set:
            return "InitFromCamera"
        return "ClearCounter"

    if "_MergeDstBuffer" in uav_set:
        return "MergeBuffer"

    if "_PointBuffer" in srv_set and "_DepthMap_RW" in uav_set:
        return "ProjectPoints"

    if "_GridLevelMap_RW" in uav_set:
        return "CalculateDensity"

    if "_FilteredGridLevelMap_RW" in uav_set:
        return "GridMedianFilter"

    if "_NeighborhoodSizeMap_RW" in uav_set:
        if "_FilteredGridLevelMap" in srv_set:
            return "CalculateNeighborhoodSize"
        return "FillNeighborhoodSizeWithMinLevel"

    for lv in range(1, 7):
        if f"_DepthPyramidL{lv}_RW" in uav_set:
            return f"BuildDepthPyramidL{lv}"

    if "_CorrectedNeighborhoodSizeMap_RW" in uav_set:
        return "ApplyAdaptiveGradientCorrection"

    if "_OcclusionResultMap_RW" in uav_set:
        if "_DepthPyramidL1" in srv_set or "_ViewPositionMap" in srv_set:
            return "ComputeOcclusion"
        return "CopyColorToOcclusion"

    if "_PullPushLevel_Out_RW" in uav_set:
        return "FillHolesPullPush"

    if "_MorphColorOut_RW" in uav_set:
        return "MorphologyPass"

    for lv in range(1, 7):
        if f"_MorphTypePyramidL{lv}_RW" in uav_set:
            return f"BuildMorphPyramidL{lv}"

    if "_FinalImage_RW" in uav_set:
        if "_DepthMap_RW" in uav_set:
            return "ClearMaps"
        if "_VirtualDepthMap" in srv_set:
            return "Interpolate"
        return "FillHoles"

    if "_OriginMap_RW" in uav_set and "_DepthMap_RW" not in uav_set:
        return "VisualizeOcclusionDebug"

    if "_DestinationBuffer" in uav_set and "_SourceBuffer" in srv_set:
        return "RsMergePoints"

    if "ResultBuffer" in uav_set:
        return "HCD_CheckCollision"

    if "GridBuffer" in uav_set:
        return "HCD_ClearMeshGrid" if len(srv_set) == 0 else "HCD_BuildMeshGrid"

    if "ClusterBuffer" in uav_set:
        return "HCD_ClearClusters" if len(srv_set) == 0 else "HCD_AccumulateClusters"

    if "PrecisionBuffer" in uav_set:
        return "HCD_ClearCovariance" if len(srv_set) == 0 else "HCD_AccumulateCovariance"

    # --- Release ビルド用フォールバック: D3D11 スロット構造 + Dispatch 次元 + 実行順序で識別 ---
    n_uav = len(uav_names)
    n_srv = len(srv_names)
    n_tex = sum(1 for s in srv_names if s.lower().startswith("texture"))
    n_sbuf = sum(1 for s in srv_names if s.lower().startswith("structuredbuffer"))
    has_rwbyte = any("rwbytebuffer" in u.lower() for u in uav_names)

    if has_rwbyte:
        return "Unity_Skinning"

    # PCD_Occlusion.compute (ステレオ左右目パス)
    if dispatch_dim == (1, 1, 1) and n_uav == 1 and n_srv == 0:
        return "ClearCounter"

    if dispatch_dim[1] >= 100 and n_uav >= 5 and n_tex == 2:
        return "InitFromCamera"

    if dispatch_dim[1] == 1 and dispatch_dim[2] == 1 and n_uav == 4 and n_sbuf == 1:
        return "ProjectPoints"

    if dispatch_dim[0] >= 60 and dispatch_dim[1] >= 30 and n_uav == 2 and n_tex == 2:
        return "CalculateDensity"

    if prev_kernel == "CalculateDensity" and n_uav == 1 and n_tex == 1:
        return "GridMedianFilter"

    if (
        prev_kernel in ("GridMedianFilter", "CalculateDensity", "ProjectPoints")
        and dispatch_dim[0] >= 60
        and dispatch_dim[1] >= 30
        and n_uav == 1
        and n_tex == 2
    ):
        return "BuildDepthPyramidL1"

    if prev_kernel == "BuildDepthPyramidL1" and n_uav == 1 and n_tex == 1:
        return "BuildDepthPyramidL2"
    if prev_kernel == "BuildDepthPyramidL2" and n_uav == 1 and n_tex == 1:
        return "BuildDepthPyramidL3"
    if prev_kernel == "BuildDepthPyramidL3" and n_uav == 1 and n_tex == 1:
        return "BuildDepthPyramidL4"
    if prev_kernel == "BuildDepthPyramidL4" and n_uav == 1 and n_tex == 1:
        return "BuildDepthPyramidL5"
    if prev_kernel == "BuildDepthPyramidL5" and n_uav == 1 and n_tex == 1:
        return "BuildDepthPyramidL6"

    if dispatch_dim[1] >= 100 and n_uav >= 4 and n_tex >= 6:
        return "ComputeOcclusion"

    if prev_kernel == "BuildDepthPyramidL6" and dispatch_dim[1] >= 100 and n_uav == 1 and n_tex >= 1:
        return "ApplyAdaptiveGradientCorrection"

    if prev_kernel in ("ComputeOcclusion", "FillHoles", "MorphologyPass") and dispatch_dim[1] >= 100 and n_uav >= 1:
        return "PCD_PostOrHoleFill"

    # HCD & RealSense (カメラ描画前の前段コンピュートパス)
    if dispatch_dim[1] == 1 and dispatch_dim[2] == 1 and n_uav >= 2 and n_sbuf >= 2 and (
        tg_dim[0] == 64 or (dispatch_dim[0] >= 1000 and n_uav == 3 and n_sbuf == 3)
    ):
        return "HCD_CheckCollisionMesh"

    if dispatch_dim[1] == 1 and dispatch_dim[2] == 1 and n_uav == 1 and n_sbuf == 2:
        return "HCD_BuildMeshGrid"

    if dispatch_dim == (16, 1, 1) and n_uav == 1 and n_srv == 0:
        return "HCD_ClearMeshGrid"

    if (
        dispatch_dim[1] == 1
        and dispatch_dim[2] == 1
        and dispatch_dim[0] in (1, 2, 4, 8)
        and n_uav == 1
        and n_srv == 0
        and prev_kernel == "HCD_CheckCollisionMesh"
    ):
        return "HCD_ClearClusters"

    if dispatch_dim[1] == 1 and dispatch_dim[2] == 1 and dispatch_dim[0] >= 100 and n_uav == 1 and n_sbuf == 1:
        if prev_kernel in ("HCD_ClearClusters", "HCD_ClearCovariance"):
            return "HCD_AccumulateClusters"
        return "RsMergePoints"

    if uav_names:
        return "CS(" + "+".join(uav_names[:2]) + ")"
    return cs_entry or "main"


def _detect_pixel_pass(ps_entry, ps_srv_names, ps_cb_names):
    srv_l = {s.lower() for s in ps_srv_names}
    cb_l = {c.lower() for c in ps_cb_names}
    if "_lefttex" in srv_l or "_righttex" in srv_l:
        return "SRD_LeftAndRightToSideBySide"
    if any("homography" in s for s in srv_l) or any("homography" in c for c in cb_l):
        return "SRD_Homography"
    if any("lowpass" in s for s in srv_l) or any("lowpass" in c for c in cb_l):
        return "SRD_LowPassFilter"
    if ps_entry and ps_entry != "main":
        return ps_entry
    return ps_entry or "main"


def _classify_event(marker_path, action_name, action_type, detected_kernel, detected_pixel):
    cs = detected_kernel or ""
    cs_l = cs.lower()
    mp_l = (marker_path or "").lower()
    an_l = (action_name or "").lower()
    ps_l = (detected_pixel or "").lower()

    if cs in ("ComputeOcclusion", "CopyColorToOcclusion"):
        return "PCD_ComputeOcclusion"
    if cs.startswith("BuildDepthPyramid") or cs == "ApplyAdaptiveGradientCorrection":
        return "PCD_DepthPyramid"
    if cs in (
        "CalculateDensity",
        "GridMedianFilter",
        "CalculateNeighborhoodSize",
        "FillNeighborhoodSizeWithMinLevel",
    ):
        return "PCD_DensityAndLOD"
    if cs == "ProjectPoints":
        return "PCD_ProjectPoints"
    if cs == "InitFromCamera":
        return "PCD_InitFromCamera"
    if (
        cs.startswith("FillHoles")
        or cs.startswith("Morphology")
        or cs.startswith("BuildMorphPyramid")
        or cs in ("Interpolate", "VisualizeOcclusionDebug", "ClearSceneStatsCounter", "CountSceneStats", "PCD_PostOrHoleFill")
    ):
        return "PCD_HoleFillAndPost"
    if cs in ("MergeBuffer", "ClearMaps", "ClearCounter"):
        return "PCD_BufferMergeAndClear"

    if cs == "Unity_Skinning":
        return "Unity_MeshSkinning"

    if (
        cs in ("MergePoints", "RsMergePoints")
        or cs_l.startswith("rs")
        or "rspointcloud" in mp_l
        or "realsense" in mp_l
        or (
            action_type == "Dispatch"
            and (
                cs_l.startswith("filter")
                or cs_l.startswith("cull")
                or cs_l.startswith("transform")
            )
        )
    ):
        return "RealSense_PointCloud"

    if (
        cs_l.startswith("hcd")
        or cs_l.startswith("distance")
        or cs_l.startswith("cluster")
        or cs_l.startswith("collision")
        or cs_l.startswith("findclosest")
        or "hcd" in mp_l
    ):
        return "HCD_HapticsCollision"

    if (
        ps_l.startswith("srd_")
        or "leftandrighttosidebyside" in mp_l
        or "leftandrighttosidebyside" in ps_l
        or "homography" in mp_l
        or "homography" in ps_l
        or "lowpassfilter" in mp_l
        or "lowpassfilter" in ps_l
        or "srdisplay" in mp_l
        or "srd_" in mp_l
        or "srd" in an_l
    ):
        return "SRD_StereoAndHomography"

    if action_type in ("Dispatch", "MeshDispatch"):
        return "Other_Compute"
    if action_type == "Drawcall":
        return "VirtualObject_And_URP_Draw"
    return "Other_ClearCopyPresent"


def _fetch_event_durations_ms(controller, log_fn=print):
    available = controller.EnumerateCounters()
    if rd.GPUCounter.EventGPUDuration not in available:
        raise RuntimeError(
            "EventGPUDuration カウンターがこのキャプチャ/デバイスでサポートされていません。"
        )

    desc = controller.DescribeCounter(rd.GPUCounter.EventGPUDuration)
    scale_ms = _counter_unit_to_ms_scale(desc.unit)
    counters = [rd.GPUCounter.EventGPUDuration]

    for _ in range(WARMUP_REPLAY_PASSES):
        controller.FetchCounters(counters)

    samples_by_eid = defaultdict(list)
    for _ in range(MEASURE_REPLAY_PASSES):
        results = controller.FetchCounters(counters)
        for res in results:
            val_ms = _read_counter_value(res, desc) * scale_ms
            if val_ms < 0.0:
                val_ms = 0.0
            samples_by_eid[int(res.eventId)].append(val_ms)

    median_by_eid = {}
    for eid, vals in samples_by_eid.items():
        median_by_eid[eid] = statistics.median(vals)

    log_fn(
        f"  EventGPUDuration 取得完了: {len(median_by_eid)} イベント "
        f"(warmup={WARMUP_REPLAY_PASSES}, passes={MEASURE_REPLAY_PASSES})"
    )
    return median_by_eid


def _collect_work_actions(actions, sdfile, duration_map, marker_stack, out_list):
    for act in actions:
        act_name = act.GetName(sdfile)
        flags = int(act.flags)
        has_children = len(act.children) > 0
        is_marker = bool(flags & int(rd.ActionFlags.PushMarker)) or has_children

        if has_children:
            marker_stack.append(act_name)
            _collect_work_actions(act.children, sdfile, duration_map, marker_stack, out_list)
            marker_stack.pop()
            continue

        eid = int(act.eventId)
        if eid in duration_map and ((flags & ACTION_WORK_MASK) != 0 or not is_marker):
            dd = tuple(act.dispatchDimension) if hasattr(act, "dispatchDimension") else (0, 0, 0)
            out_list.append(
                {
                    "event_id": eid,
                    "marker_path": " > ".join(marker_stack) if marker_stack else "(Root)",
                    "action_name": act_name,
                    "action_type": _action_type_label(act.flags),
                    "dispatch_dim": dd,
                    "duration_ms": duration_map[eid],
                }
            )


def _extract_reflection_names(refl):
    if refl is None:
        return "", [], [], [], (0, 0, 0)
    entry = refl.entryPoint or ""
    srv_names = [r.name for r in refl.readOnlyResources if r.name]
    uav_names = [r.name for r in refl.readWriteResources if r.name]
    cb_names = [cb.name for cb in refl.constantBlocks if cb.name]
    tg_dim = tuple(refl.dispatchThreadsDimension) if hasattr(refl, "dispatchThreadsDimension") else (0, 0, 0)
    return entry, srv_names, uav_names, cb_names, tg_dim


def _extract_capture_events(controller, log_fn=print):
    duration_map = _fetch_event_durations_ms(controller, log_fn=log_fn)
    sdfile = controller.GetStructuredFile()
    root_actions = controller.GetRootActions()

    work_actions = []
    _collect_work_actions(root_actions, sdfile, duration_map, [], work_actions)

    events = []
    prev_kernel = ""
    for item in work_actions:
        eid = item["event_id"]
        controller.SetFrameEvent(eid, False)
        pipe = controller.GetPipelineState()

        action_type = item["action_type"]
        dispatch_dim = item["dispatch_dim"]
        is_compute_action = action_type in ("Dispatch", "MeshDispatch")

        cs_entry = ""
        cs_srv = []
        cs_uav = []
        tg_dim = (0, 0, 0)
        if is_compute_action:
            try:
                cs_refl = pipe.GetShaderReflection(rd.ShaderStage.Compute)
                cs_entry, cs_srv, cs_uav, _, tg_dim = _extract_reflection_names(cs_refl)
            except Exception:
                pass

        ps_entry = ""
        ps_srv = []
        ps_cb = []
        if action_type == "Drawcall":
            try:
                ps_refl = pipe.GetShaderReflection(rd.ShaderStage.Pixel)
                ps_entry, ps_srv, _, ps_cb, _ = _extract_reflection_names(ps_refl)
            except Exception:
                pass

        if is_compute_action:
            detected_kernel = _detect_compute_kernel(
                cs_entry, cs_srv, cs_uav, dispatch_dim, tg_dim, prev_kernel=prev_kernel
            )
            prev_kernel = detected_kernel
        else:
            detected_kernel = ""

        detected_pixel = _detect_pixel_pass(ps_entry, ps_srv, ps_cb) if action_type == "Drawcall" else ""

        category = _classify_event(
            item["marker_path"],
            item["action_name"],
            action_type,
            detected_kernel,
            detected_pixel,
        )

        dur_ms = item["duration_ms"]
        disp_str = f"{dispatch_dim[0]}x{dispatch_dim[1]}x{dispatch_dim[2]}" if any(dispatch_dim) else ""
        events.append(
            {
                "EventId": eid,
                "MarkerPath": item["marker_path"],
                "Category": category,
                "ActionType": action_type,
                "ActionName": item["action_name"],
                "DetectedKernel": detected_kernel or detected_pixel,
                "DispatchDim": disp_str,
                "UAVResources": ";".join(cs_uav),
                "SRVResources": ";".join(cs_srv if is_compute_action else ps_srv),
                "GPUDurationMs": dur_ms,
                "GPUDurationUs": dur_ms * 1000.0,
            }
        )

    return events


def _compute_stats(values):
    if not values:
        return {
            "count": 0,
            "mean": 0.0,
            "median": 0.0,
            "std": 0.0,
            "min": 0.0,
            "max": 0.0,
        }
    n = len(values)
    mean_v = sum(values) / n
    med_v = statistics.median(values)
    std_v = statistics.stdev(values) if n > 1 else 0.0
    return {
        "count": n,
        "mean": mean_v,
        "median": med_v,
        "std": std_v,
        "min": min(values),
        "max": max(values),
    }


def _write_events_csv(csv_path, events):
    os.makedirs(os.path.dirname(csv_path), exist_ok=True)
    with open(csv_path, "w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f, lineterminator="\r\n")
        writer.writerow(
            [
                "EventId",
                "MarkerPath",
                "Category",
                "ActionType",
                "ActionName",
                "DetectedKernel",
                "DispatchDim",
                "UAVResources",
                "SRVResources",
                "GPUDurationMs",
                "GPUDurationUs",
            ]
        )
        for ev in events:
            writer.writerow(
                [
                    ev["EventId"],
                    ev["MarkerPath"],
                    ev["Category"],
                    ev["ActionType"],
                    ev["ActionName"],
                    ev["DetectedKernel"],
                    ev["DispatchDim"],
                    ev["UAVResources"],
                    ev["SRVResources"],
                    f"{ev['GPUDurationMs']:.6f}",
                    f"{ev['GPUDurationUs']:.3f}",
                ]
            )


def _aggregate_and_write_summary(capture_records, output_dir):
    num_frames = len(capture_records)
    frame_totals = [sum(e["GPUDurationMs"] for e in rec["events"]) for rec in capture_records]
    total_stats = _compute_stats(frame_totals)
    total_mean_ms = total_stats["mean"] if total_stats["mean"] > 0.0 else 1e-9

    cat_frame_sums = defaultdict(lambda: [0.0] * num_frames)
    cat_event_counts = defaultdict(lambda: [0] * num_frames)

    kernel_frame_sums = defaultdict(lambda: [0.0] * num_frames)
    kernel_event_counts = defaultdict(lambda: [0] * num_frames)

    rollup_defs = [
        (
            "PCD_Occlusion_Pipeline_Total (PCD全Compute合計)",
            lambda e: e["Category"].startswith("PCD_"),
        ),
        (
            "PCD_ComputeOcclusion_Only (遮蔽判定コアComputeOcclusionのみ)",
            lambda e: e["Category"] == "PCD_ComputeOcclusion" and e["DetectedKernel"] == "ComputeOcclusion",
        ),
        (
            "PCD_PreProcess_And_Pyramid (投影・密度・LOD・深度ピラミッド)",
            lambda e: e["Category"]
            in (
                "PCD_InitFromCamera",
                "PCD_ProjectPoints",
                "PCD_DensityAndLOD",
                "PCD_DepthPyramid",
                "PCD_BufferMergeAndClear",
            ),
        ),
        (
            "HCD_HapticsCollision_Total (HCD触覚衝突判定Compute合計)",
            lambda e: e["Category"] == "HCD_HapticsCollision",
        ),
        (
            "RealSense_PointCloud_Total (RealSense点群統合Compute合計)",
            lambda e: e["Category"] == "RealSense_PointCloud",
        ),
        (
            "Draw_And_SRD_Total (仮想描画 + SRDステレオ・ホモグラフィ)",
            lambda e: e["Category"] in ("VirtualObject_And_URP_Draw", "SRD_StereoAndHomography"),
        ),
    ]
    rollup_frame_sums = {name: [0.0] * num_frames for name, _ in rollup_defs}
    rollup_event_counts = {name: [0] * num_frames for name, _ in rollup_defs}

    all_events_first = capture_records[0]["events"] if capture_records else []

    for fi, rec in enumerate(capture_records):
        for ev in rec["events"]:
            cat = ev["Category"]
            dur = ev["GPUDurationMs"]
            cat_frame_sums[cat][fi] += dur
            cat_event_counts[cat][fi] += 1

            det = ev["DetectedKernel"]
            if ev["ActionType"] in ("Dispatch", "MeshDispatch") and det:
                kname = f"{cat} :: {det}"
            elif det and det != "main":
                kname = f"{cat} :: {det}"
            else:
                kname = f"{cat} :: {ev['ActionType']}:{ev['ActionName']}"
            kernel_frame_sums[kname][fi] += dur
            kernel_event_counts[kname][fi] += 1

            for rname, pred in rollup_defs:
                if pred(ev):
                    rollup_frame_sums[rname][fi] += dur
                    rollup_event_counts[rname][fi] += 1

    rollup_rows = []
    for rname, _ in rollup_defs:
        vals = rollup_frame_sums[rname]
        st = _compute_stats(vals)
        ev_mean = sum(rollup_event_counts[rname]) / num_frames
        rollup_rows.append(
            {
                "GroupType": "Rollup",
                "Name": rname,
                "Frames": num_frames,
                "EventsPerFrameMean": ev_mean,
                "MeanMs": st["mean"],
                "MedianMs": st["median"],
                "StdDevMs": st["std"],
                "MinMs": st["min"],
                "MaxMs": st["max"],
                "SharePct": (st["mean"] / total_mean_ms) * 100.0,
            }
        )

    category_rows = []
    for cat, vals in cat_frame_sums.items():
        st = _compute_stats(vals)
        ev_mean = sum(cat_event_counts[cat]) / num_frames
        category_rows.append(
            {
                "GroupType": "Category",
                "Name": cat,
                "Frames": num_frames,
                "EventsPerFrameMean": ev_mean,
                "MeanMs": st["mean"],
                "MedianMs": st["median"],
                "StdDevMs": st["std"],
                "MinMs": st["min"],
                "MaxMs": st["max"],
                "SharePct": (st["mean"] / total_mean_ms) * 100.0,
            }
        )
    category_rows.sort(key=lambda r: -r["MeanMs"])

    kernel_rows = []
    for kname, vals in kernel_frame_sums.items():
        st = _compute_stats(vals)
        ev_mean = sum(kernel_event_counts[kname]) / num_frames
        kernel_rows.append(
            {
                "GroupType": "KernelOrPass",
                "Name": kname,
                "Frames": num_frames,
                "EventsPerFrameMean": ev_mean,
                "MeanMs": st["mean"],
                "MedianMs": st["median"],
                "StdDevMs": st["std"],
                "MinMs": st["min"],
                "MaxMs": st["max"],
                "SharePct": (st["mean"] / total_mean_ms) * 100.0,
            }
        )
    kernel_rows.sort(key=lambda r: -r["MeanMs"])

    summary_csv_path = os.path.join(output_dir, "rdoc_summary_passes.csv")
    with open(summary_csv_path, "w", encoding="utf-8-sig", newline="") as f:
        writer = csv.writer(f, lineterminator="\r\n")
        writer.writerow(
            [
                "GroupType",
                "Name",
                "Frames",
                "EventsPerFrameMean",
                "MeanMs",
                "MedianMs",
                "StdDevMs",
                "MinMs",
                "MaxMs",
                "PerEyeMeanMs",
                "PerEyeMedianMs",
                "ShareOfTotalGpuPct",
            ]
        )
        writer.writerow(
            [
                "Total",
                "ALL_GPU_EVENTS",
                num_frames,
                f"{(sum(len(r['events']) for r in capture_records) / num_frames):.2f}",
                f"{total_stats['mean']:.6f}",
                f"{total_stats['median']:.6f}",
                f"{total_stats['std']:.6f}",
                f"{total_stats['min']:.6f}",
                f"{total_stats['max']:.6f}",
                f"{(total_stats['mean'] * 0.5):.6f}",
                f"{(total_stats['median'] * 0.5):.6f}",
                "100.00",
            ]
        )
        for row in rollup_rows + category_rows + kernel_rows:
            writer.writerow(
                [
                    row["GroupType"],
                    row["Name"],
                    row["Frames"],
                    f"{row['EventsPerFrameMean']:.2f}",
                    f"{row['MeanMs']:.6f}",
                    f"{row['MedianMs']:.6f}",
                    f"{row['StdDevMs']:.6f}",
                    f"{row['MinMs']:.6f}",
                    f"{row['MaxMs']:.6f}",
                    f"{(row['MeanMs'] * 0.5):.6f}",
                    f"{(row['MedianMs'] * 0.5):.6f}",
                    f"{row['SharePct']:.2f}",
                ]
            )

    lines = []
    lines.append("================================================================================")
    lines.append(" RenderDoc GPU パス別処理時間サマリー (EventGPUDuration)")
    lines.append("================================================================================")
    lines.append(f"解析時刻           : {datetime.datetime.now().strftime('%Y-%m-%d %H:%M:%S')}")
    lines.append(f"解析フレーム数     : {num_frames} (.rdc)")
    lines.append(
        f"計測方式           : EventGPUDuration (warmup={WARMUP_REPLAY_PASSES}, replay={MEASURE_REPLAY_PASSES}回中央値)"
    )
    lines.append("対象キャプチャ:")
    for fi, rec in enumerate(capture_records):
        lines.append(
            f"  [{fi + 1}] {os.path.basename(rec['rdc_path'])} "
            f"(events={len(rec['events'])}, sum={frame_totals[fi]:.4f} ms)"
        )
    lines.append("")
    lines.append(
        f"総 GPU イベント時間合計: Mean={total_stats['mean']:.4f} ms (1眼 {total_stats['mean']*0.5:.4f}), "
        f"Median={total_stats['median']:.4f} ms (1眼 {total_stats['median']*0.5:.4f}), "
        f"SD={total_stats['std']:.4f} ms, Min/Max={total_stats['min']:.4f}/{total_stats['max']:.4f} ms"
    )
    lines.append("")
    lines.append("--------------------------------------------------------------------------------")
    lines.append("[0] オクルージョン計算 (PCD Compute Shader) 合計サマリー (1フレーム = ステレオ2眼合計)")
    lines.append("--------------------------------------------------------------------------------")
    for row in rollup_rows:
        lines.append(
            f"  {row['Name']}\n"
            f"      ステレオ合計: Mean={row['MeanMs']:7.4f} ms | Med={row['MedianMs']:7.4f} ms | "
            f"SD={row['StdDevMs']:6.4f} | Min/Max={row['MinMs']:6.4f}/{row['MaxMs']:6.4f} | Share={row['SharePct']:5.2f}%\n"
            f"      1眼換算(/2) : Mean={row['MeanMs']*0.5:7.4f} ms | Med={row['MedianMs']*0.5:7.4f} ms | Events/f={row['EventsPerFrameMean']:4.1f}"
        )
    lines.append("")
    lines.append("--------------------------------------------------------------------------------")
    lines.append("[1] カテゴリ別 GPU 時間内訳 (1フレーム合計・複数キャプチャ統計)")
    lines.append("--------------------------------------------------------------------------------")
    for row in category_rows:
        lines.append(
            f"  {row['Name']:<28s} | Mean={row['MeanMs']:7.4f} ms | Med={row['MedianMs']:7.4f} ms | "
            f"SD={row['StdDevMs']:6.4f} | Share={row['SharePct']:5.2f}% | Events/f={row['EventsPerFrameMean']:5.1f}"
        )
    lines.append("")
    lines.append("--------------------------------------------------------------------------------")
    lines.append("[2] カーネル / パス別内訳 (上位 35 項目)")
    lines.append("--------------------------------------------------------------------------------")
    for row in kernel_rows[:35]:
        lines.append(
            f"  {row['Name']:<52s} | Mean={row['MeanMs']:7.4f} ms | Med={row['MedianMs']:7.4f} ms | "
            f"Share={row['SharePct']:5.2f}% | Events/f={row['EventsPerFrameMean']:5.1f}"
        )
    lines.append("")
    lines.append("--------------------------------------------------------------------------------")
    lines.append("[3] 先頭フレームの個別イベント所要時間 (上位 25 項目)")
    lines.append("--------------------------------------------------------------------------------")
    top_events = sorted(all_events_first, key=lambda e: -e["GPUDurationMs"])[:25]
    for ev in top_events:
        shader_tag = ev["DetectedKernel"] or "-"
        lines.append(
            f"  EID={ev['EventId']:5d} | {ev['GPUDurationMs']:7.4f} ms ({ev['GPUDurationUs']:8.1f} us) | "
            f"{ev['Category']:<26s} | {shader_tag:<32s} | {ev['ActionName']}"
        )

    report_text = "\r\n".join(lines) + "\r\n"
    report_txt_path = os.path.join(output_dir, "rdoc_summary_report.txt")
    with open(report_txt_path, "w", encoding="utf-8-sig", newline="") as f:
        f.write(report_text)

    return summary_csv_path, report_txt_path, report_text


def _analyze_rdc_file_headless(rdc_path, log_fn=print):
    cap = rd.OpenCaptureFile()
    try:
        res = cap.OpenFile(rdc_path, "", None)
        if not _is_result_ok(res):
            raise RuntimeError(f"OpenFile 失敗 ({rdc_path}): {res}")

        status, controller = cap.OpenCapture(rd.ReplayOptions(), None)
        if not _is_result_ok(status) or controller is None:
            raise RuntimeError(f"OpenCapture 失敗 ({rdc_path}): {status}")

        try:
            return _extract_capture_events(controller, log_fn=log_fn)
        finally:
            controller.Shutdown()
    finally:
        cap.Shutdown()


def export_rdc_files(rdc_paths, output_dir, log_fn=print):
    if rd is None:
        raise RuntimeError("renderdoc モジュールが見つかりません。QRenderDoc 環境内で実行してください。")
    if not rdc_paths:
        raise ValueError("解析対象の .rdc ファイルが指定されていません。")

    os.makedirs(output_dir, exist_ok=True)
    capture_records = []
    event_csv_paths = []

    for rdc_path in rdc_paths:
        log_fn(f"解析中: {rdc_path}")
        events = _analyze_rdc_file_headless(rdc_path, log_fn=log_fn)
        stem = os.path.splitext(os.path.basename(rdc_path))[0]
        ev_csv = os.path.join(output_dir, f"rdoc_events_{stem}.csv")
        _write_events_csv(ev_csv, events)
        event_csv_paths.append(ev_csv)
        capture_records.append({"rdc_path": rdc_path, "events": events})

    summary_csv_path, report_txt_path, report_text = _aggregate_and_write_summary(
        capture_records, output_dir
    )
    return {
        "event_csv_paths": event_csv_paths,
        "summary_csv_path": summary_csv_path,
        "report_txt_path": report_txt_path,
        "report_text": report_text,
    }


def export_active_capture(pyrenderdoc_ctx, output_dir=None, input_dir=None, log_fn=print):
    if not pyrenderdoc_ctx.IsCaptureLoaded():
        raise RuntimeError("QRenderDoc にキャプチャ (.rdc) が読み込まれていません。")

    loaded_path = pyrenderdoc_ctx.GetCaptureFilename()
    target_dir = input_dir or os.path.dirname(loaded_path)
    out_dir = output_dir or target_dir or os.getcwd()
    os.makedirs(out_dir, exist_ok=True)

    sibling_rdcs = sorted(glob.glob(os.path.join(target_dir, "*.rdc"))) if target_dir else []
    if not sibling_rdcs and loaded_path:
        sibling_rdcs = [loaded_path]

    loaded_norm = os.path.normcase(os.path.abspath(loaded_path)) if loaded_path else ""
    capture_records = []
    event_csv_paths = []

    for rdc_path in sibling_rdcs:
        norm_p = os.path.normcase(os.path.abspath(rdc_path))
        if norm_p == loaded_norm:
            log_fn(f"解析中 (UI読み込み済み): {rdc_path}")
            holder = {}

            def _run_on_loaded(ctrl):
                holder["events"] = _extract_capture_events(ctrl, log_fn=log_fn)

            pyrenderdoc_ctx.Replay().BlockInvoke(_run_on_loaded)
            events = holder.get("events", [])
        else:
            log_fn(f"解析中: {rdc_path}")
            events = _analyze_rdc_file_headless(rdc_path, log_fn=log_fn)

        stem = os.path.splitext(os.path.basename(rdc_path))[0]
        ev_csv = os.path.join(out_dir, f"rdoc_events_{stem}.csv")
        _write_events_csv(ev_csv, events)
        event_csv_paths.append(ev_csv)
        capture_records.append({"rdc_path": rdc_path, "events": events})

    summary_csv_path, report_txt_path, report_text = _aggregate_and_write_summary(
        capture_records, out_dir
    )
    return {
        "event_csv_paths": event_csv_paths,
        "summary_csv_path": summary_csv_path,
        "report_txt_path": report_txt_path,
        "report_text": report_text,
    }


def _run_from_qrenderdoc_shell():
    out_dir = os.environ.get("RTO_RDOC_AUTO_EXPORT_DIR") or None
    in_dir = os.environ.get("RTO_RDOC_INPUT_DIR") or None
    res = export_active_capture(pyrenderdoc, output_dir=out_dir, input_dir=in_dir, log_fn=print)
    print(res["report_text"])
    print("出力ファイル:")
    print(f"  Summary TXT : {res['report_txt_path']}")
    print(f"  Summary CSV : {res['summary_csv_path']}")
    for p in res["event_csv_paths"]:
        print(f"  Event CSV   : {p}")


if __name__ == "__main__" and "pyrenderdoc" in globals():
    _run_from_qrenderdoc_shell()
