// =============================================================================
// PCDSceneStatsCalculator.cs
// -----------------------------------------------------------------------------
// シーン統計（手の3D点数・仮想オブジェクト画素数・実測点群画素数・背景画素数）の
// 基本統計量（平均・中央値・標準偏差・P95/P99・最小/最大・画面占有率）の算出および
// レポート/CSVファイルの出力を担当する Pure C# クラス。
// =============================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

/// <summary>
/// 1回のカメラ描画パスから取得したシーン統計サンプル。
/// </summary>
public struct PCDSceneStatsSample
{
    public int FrameIndex;
    public double ElapsedSeconds;
    public string CameraName;
    public int ScreenWidth;
    public int ScreenHeight;
    public int HandPointCount;
    public int TotalInputPointCount;
    public uint VirtualPixelsPreProj;
    public uint EvalVirtualPixels;
    public uint ProjectedHandPixels;
    public uint BackgroundPixels;

    /// <summary> スクリーン総画素数。 </summary>
    public long TotalScreenPixels => (long)ScreenWidth * ScreenHeight;

    /// <summary>
    /// 3D点群の投影によって直接上書き（単純Zテストで手前に位置する点群画素により置換）された仮想オブジェクト画素数。
    /// </summary>
    public uint DirectHandOverlapPixels => VirtualPixelsPreProj >= EvalVirtualPixels
        ? VirtualPixelsPreProj - EvalVirtualPixels
        : 0u;
}

/// <summary>
/// 数値系列に対する基本統計量。
/// </summary>
public struct PCDMetricSummary
{
    public int Count;
    public double Mean;
    public double Median;
    public double StdDev;
    public double P95;
    public double P99;
    public double Min;
    public double Max;
}

/// <summary>
/// サマリー CSV 出力用の 1 行レコード。
/// </summary>
public struct PCDSceneStatsSummaryRow
{
    public string Scope;
    public string Metric;
    public string Unit;
    public PCDMetricSummary Stats;
    public double ScreenPercentMean;
    public double ScreenPercentMedian;
}

/// <summary>
/// シーン統計の集計ロジックおよびテキスト/CSV エクスポート処理。
/// </summary>
public static class PCDSceneStatsCalculator
{
    private sealed class FrameGroup
    {
        public int FrameIndex;
        public readonly List<PCDSceneStatsSample> Samples = new List<PCDSceneStatsSample>(4);
    }

    /// <summary>
    /// 値リストから平均・中央値・不偏標準偏差・線形補間パーセンタイルを算出する。
    /// </summary>
    public static PCDMetricSummary ComputeSummary(List<double> values)
    {
        var result = new PCDMetricSummary();
        if (values == null || values.Count == 0)
        {
            return result;
        }

        int n = values.Count;
        var sorted = new List<double>(values);
        sorted.Sort();

        double sum = 0.0;
        for (int i = 0; i < n; i++)
        {
            sum += sorted[i];
        }
        double mean = sum / n;

        double median;
        if ((n & 1) == 1)
        {
            median = sorted[n / 2];
        }
        else
        {
            median = 0.5 * (sorted[(n / 2) - 1] + sorted[n / 2]);
        }

        double stdDev = 0.0;
        if (n > 1)
        {
            double sqSum = 0.0;
            for (int i = 0; i < n; i++)
            {
                double diff = sorted[i] - mean;
                sqSum += diff * diff;
            }
            stdDev = Math.Sqrt(sqSum / (n - 1));
        }

        result.Count = n;
        result.Mean = mean;
        result.Median = median;
        result.StdDev = stdDev;
        result.P95 = ComputePercentile(sorted, 0.95);
        result.P99 = ComputePercentile(sorted, 0.99);
        result.Min = sorted[0];
        result.Max = sorted[n - 1];
        return result;
    }

    private static double ComputePercentile(List<double> sorted, double p)
    {
        int n = sorted.Count;
        if (n == 0) return 0.0;
        if (n == 1) return sorted[0];

        double idx = p * (n - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi) return sorted[lo];
        double t = idx - lo;
        return sorted[lo] * (1.0 - t) + sorted[hi] * t;
    }

    /// <summary>
    /// サンプル列から日本語の統計レポート文字列、Inspector 向け簡易サマリー、および CSV 行データを生成する。
    /// </summary>
    public static string BuildSummaryReport(
        IReadOnlyList<PCDSceneStatsSample> samples,
        double measuredDurationSec,
        out string compactInspectorText,
        out List<PCDSceneStatsSummaryRow> summaryRows)
    {
        summaryRows = new List<PCDSceneStatsSummaryRow>();
        if (samples == null || samples.Count == 0)
        {
            compactInspectorText = "有効なサンプルが 0 件のため集計できませんでした。";
            return compactInspectorText;
        }

        CultureInfo inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(4096);

        // 1. フレーム単位のグループ化と最頻カメラ数の抽出（ステレオフレームの欠けを除外）
        List<FrameGroup> completeFrames = BuildCompleteFrames(samples, out int modalCameraCount);
        int screenW = samples[0].ScreenWidth;
        int screenH = samples[0].ScreenHeight;
        double singleEyePixels = (double)screenW * screenH;
        double stereoScreenPixels = singleEyePixels * modalCameraCount;

        sb.AppendLine("================================================================================");
        sb.AppendLine(" RealTimeOcclusion シーン統計レポート（手の点数・仮想オブジェクト画素数）");
        sb.AppendLine("================================================================================");
        sb.AppendLine($"計測時刻           : {DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", inv)}");
        sb.AppendLine($"実測経過時間 [s]   : {measuredDurationSec.ToString("F3", inv)}");
        sb.AppendLine($"総眼パス数         : {samples.Count.ToString(inv)}");
        sb.AppendLine($"完全フレーム数     : {completeFrames.Count.ToString(inv)} (1フレームあたり眼数 = {modalCameraCount.ToString(inv)})");
        sb.AppendLine($"1眼解像度          : {screenW.ToString(inv)} x {screenH.ToString(inv)} ({((long)singleEyePixels).ToString("N0", inv)} px)");
        AppendControllerSnapshot(sb);
        sb.AppendLine();

        // 2. 1フレームあたり統計（ステレオ統合）
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"[1] 1フレームあたり統計（対象フレーム数: {completeFrames.Count.ToString(inv)}, 眼数/frame: {modalCameraCount.ToString(inv)}）");
        sb.AppendLine("--------------------------------------------------------------------------------");

        var handPtValues = new List<double>(completeFrames.Count);
        var totalPtValues = new List<double>(completeFrames.Count);
        var sumPreVirt = new List<double>(completeFrames.Count);
        var sumEvalVirt = new List<double>(completeFrames.Count);
        var sumHandPx = new List<double>(completeFrames.Count);
        var sumOverlapPx = new List<double>(completeFrames.Count);
        var sumBgPx = new List<double>(completeFrames.Count);
        var eyeMeanPreVirt = new List<double>(completeFrames.Count);
        var eyeMeanEvalVirt = new List<double>(completeFrames.Count);
        var eyeMeanHandPx = new List<double>(completeFrames.Count);
        var eyeMeanOverlapPx = new List<double>(completeFrames.Count);
        var eyeMeanBgPx = new List<double>(completeFrames.Count);
        var skipRatioValidPct = new List<double>(completeFrames.Count);

        for (int i = 0; i < completeFrames.Count; i++)
        {
            var grp = completeFrames[i].Samples;
            // HandPointCount はステレオ両目で共有する 3D 点群数のため加算せず先頭値を使用
            handPtValues.Add(grp[0].HandPointCount);
            totalPtValues.Add(grp[0].TotalInputPointCount);

            double pre = 0.0;
            double eval = 0.0;
            double handPx = 0.0;
            double overlap = 0.0;
            double bg = 0.0;
            for (int j = 0; j < grp.Count; j++)
            {
                pre += grp[j].VirtualPixelsPreProj;
                eval += grp[j].EvalVirtualPixels;
                handPx += grp[j].ProjectedHandPixels;
                overlap += grp[j].DirectHandOverlapPixels;
                bg += grp[j].BackgroundPixels;
            }

            sumPreVirt.Add(pre);
            sumEvalVirt.Add(eval);
            sumHandPx.Add(handPx);
            sumOverlapPx.Add(overlap);
            sumBgPx.Add(bg);

            double eyeDiv = grp.Count > 0 ? grp.Count : 1.0;
            eyeMeanPreVirt.Add(pre / eyeDiv);
            eyeMeanEvalVirt.Add(eval / eyeDiv);
            eyeMeanHandPx.Add(handPx / eyeDiv);
            eyeMeanOverlapPx.Add(overlap / eyeDiv);
            eyeMeanBgPx.Add(bg / eyeDiv);

            double validPx = eval + handPx;
            skipRatioValidPct.Add(validPx > 0.0 ? (handPx / validPx) * 100.0 : 0.0);
        }

        PCDMetricSummary handSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame", "HandPointCount (3D手点群数)", "pts", handPtValues, 0.0);
        AddAndFormatMetric(sb, summaryRows, "PerFrame", "TotalInputPointCount (総入力点数)", "pts", totalPtValues, 0.0);
        sb.AppendLine();
        sb.AppendLine("  [ステレオ合計 (全眼合算 / frame)]");
        AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "VirtualPixelsPreProj (投影前仮想画素)", "px", sumPreVirt, stereoScreenPixels);
        PCDMetricSummary stereoEvalSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "EvalVirtualPixels (P_virt: 判定対象)", "px", sumEvalVirt, stereoScreenPixels);
        PCDMetricSummary stereoHandPxSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "ProjectedHandPixels (P_meas: 実測点群画素)", "px", sumHandPx, stereoScreenPixels);
        AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "DirectHandOverlapPixels (手点群で直接置換)", "px", sumOverlapPx, stereoScreenPixels);
        AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "BackgroundPixels (P_bg: 背景画素)", "px", sumBgPx, stereoScreenPixels);
        AddAndFormatMetric(sb, summaryRows, "PerFrame_StereoSum", "SkipRatio_AmongValid (有効画素内スキップ率 P_meas/(P_virt+P_meas))", "%", skipRatioValidPct, 0.0);

        sb.AppendLine();
        sb.AppendLine("  [1フレーム内 眼平均 (StereoSum / 眼数)]");
        PCDMetricSummary eyePreSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame_PerEyeMean", "VirtualPixelsPreProj (投影前仮想画素)", "px", eyeMeanPreVirt, singleEyePixels);
        PCDMetricSummary eyeEvalSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame_PerEyeMean", "EvalVirtualPixels (P_virt: 判定対象)", "px", eyeMeanEvalVirt, singleEyePixels);
        PCDMetricSummary eyeHandPxSummary = AddAndFormatMetric(sb, summaryRows, "PerFrame_PerEyeMean", "ProjectedHandPixels (P_meas: 実測点群画素)", "px", eyeMeanHandPx, singleEyePixels);
        AddAndFormatMetric(sb, summaryRows, "PerFrame_PerEyeMean", "DirectHandOverlapPixels (手点群で直接置換)", "px", eyeMeanOverlapPx, singleEyePixels);
        AddAndFormatMetric(sb, summaryRows, "PerFrame_PerEyeMean", "BackgroundPixels (P_bg: 背景画素)", "px", eyeMeanBgPx, singleEyePixels);
        sb.AppendLine();

        // 3. カメラ（左右目）別内訳
        var byCamera = new SortedDictionary<string, List<PCDSceneStatsSample>>(StringComparer.Ordinal);
        for (int i = 0; i < samples.Count; i++)
        {
            string cam = string.IsNullOrEmpty(samples[i].CameraName) ? "UnknownCamera" : samples[i].CameraName;
            if (!byCamera.TryGetValue(cam, out var list))
            {
                list = new List<PCDSceneStatsSample>();
                byCamera[cam] = list;
            }
            list.Add(samples[i]);
        }

        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine("[2] カメラ（左右目）別内訳");
        sb.AppendLine("--------------------------------------------------------------------------------");
        foreach (var kv in byCamera)
        {
            AppendPassGroupStats(sb, summaryRows, $"Camera:{kv.Key}", kv.Key, kv.Value);
        }

        // 4. 全眼パス統合（1眼あたり）
        sb.AppendLine("--------------------------------------------------------------------------------");
        sb.AppendLine($"[3] 全眼パス統合統計（1眼あたり, N={samples.Count.ToString(inv)}）");
        sb.AppendLine("--------------------------------------------------------------------------------");
        AppendPassGroupStats(sb, summaryRows, "AllEyePasses", "全カメラ統合 (1眼あたり)", samples);

        // Inspector 向け簡潔サマリー
        var compactSb = new StringBuilder(512);
        compactSb.AppendLine($"計測完了: {completeFrames.Count.ToString(inv)} frames / {samples.Count.ToString(inv)} eye passes ({measuredDurationSec.ToString("F2", inv)} s)");
        compactSb.AppendLine($"手の3D点数: 平均 {handSummary.Mean.ToString("N1", inv)} / 中央値 {handSummary.Median.ToString("N1", inv)} pts");
        compactSb.AppendLine($"判定対象仮想画素 P_virt [1眼]: 平均 {eyeEvalSummary.Mean.ToString("N1", inv)} ({Pct(eyeEvalSummary.Mean, singleEyePixels)}) / 中央値 {eyeEvalSummary.Median.ToString("N1", inv)} px");
        compactSb.AppendLine($"投影前仮想画素 [1眼]: 平均 {eyePreSummary.Mean.ToString("N1", inv)} ({Pct(eyePreSummary.Mean, singleEyePixels)}) / 中央値 {eyePreSummary.Median.ToString("N1", inv)} px");
        compactSb.AppendLine($"実測点群画素 P_meas [1眼]: 平均 {eyeHandPxSummary.Mean.ToString("N1", inv)} ({Pct(eyeHandPxSummary.Mean, singleEyePixels)}) / 中央値 {eyeHandPxSummary.Median.ToString("N1", inv)} px");
        compactSb.Append($"ステレオ合計 P_virt: 平均 {stereoEvalSummary.Mean.ToString("N1", inv)} / 中央値 {stereoEvalSummary.Median.ToString("N1", inv)} px | P_meas: 平均 {stereoHandPxSummary.Mean.ToString("N1", inv)} px");
        compactInspectorText = compactSb.ToString();

        return sb.ToString();
    }

    /// <summary>
    /// サマリーテキスト、サマリーCSV、フレーム別生データCSVを指定ディレクトリに出力する。
    /// </summary>
    public static void ExportFiles(
        string outputDirectory,
        IReadOnlyList<PCDSceneStatsSample> samples,
        string summaryReportText,
        IReadOnlyList<PCDSceneStatsSummaryRow> summaryRows,
        out string summaryTxtPath,
        out string summaryCsvPath,
        out string framesCsvPath)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            outputDirectory = "Assets/HandTrackingData/SceneStats";
        }
        Directory.CreateDirectory(outputDirectory);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        summaryTxtPath = Path.Combine(outputDirectory, $"pcd_stats_summary_{timestamp}.txt");
        summaryCsvPath = Path.Combine(outputDirectory, $"pcd_stats_summary_{timestamp}.csv");
        framesCsvPath = Path.Combine(outputDirectory, $"pcd_stats_frames_{timestamp}.csv");

        Encoding utf8Bom = new UTF8Encoding(true);
        File.WriteAllText(summaryTxtPath, NormalizeCrlf(summaryReportText), utf8Bom);
        File.WriteAllText(summaryCsvPath, BuildSummaryCsv(summaryRows), utf8Bom);
        File.WriteAllText(framesCsvPath, BuildFramesCsv(samples), utf8Bom);
    }

    private static List<FrameGroup> BuildCompleteFrames(IReadOnlyList<PCDSceneStatsSample> samples, out int modalCameraCount)
    {
        var frameMap = new SortedDictionary<int, FrameGroup>();
        for (int i = 0; i < samples.Count; i++)
        {
            int frameIdx = samples[i].FrameIndex;
            if (!frameMap.TryGetValue(frameIdx, out var group))
            {
                group = new FrameGroup { FrameIndex = frameIdx };
                frameMap[frameIdx] = group;
            }
            group.Samples.Add(samples[i]);
        }

        // 1フレームあたりの眼数（例: 左右目で2）の最頻値を特定し、境界の片目欠損フレームを除外する
        var countHistogram = new Dictionary<int, int>();
        foreach (var kv in frameMap)
        {
            int c = kv.Value.Samples.Count;
            countHistogram.TryGetValue(c, out int freq);
            countHistogram[c] = freq + 1;
        }

        modalCameraCount = 1;
        int bestFreq = -1;
        foreach (var kv in countHistogram)
        {
            if (kv.Value > bestFreq || (kv.Value == bestFreq && kv.Key > modalCameraCount))
            {
                bestFreq = kv.Value;
                modalCameraCount = kv.Key;
            }
        }

        var complete = new List<FrameGroup>(frameMap.Count);
        foreach (var kv in frameMap)
        {
            if (kv.Value.Samples.Count == modalCameraCount)
            {
                complete.Add(kv.Value);
            }
        }

        if (complete.Count == 0)
        {
            foreach (var kv in frameMap)
            {
                complete.Add(kv.Value);
            }
        }
        return complete;
    }

    private static void AppendPassGroupStats(
        StringBuilder sb,
        List<PCDSceneStatsSummaryRow> rows,
        string scopeKey,
        string headerTitle,
        IReadOnlyList<PCDSceneStatsSample> groupSamples)
    {
        int n = groupSamples.Count;
        var handPts = new List<double>(n);
        var preVirt = new List<double>(n);
        var evalVirt = new List<double>(n);
        var handPx = new List<double>(n);
        var overlapPx = new List<double>(n);
        var bgPx = new List<double>(n);

        double screenPx = n > 0 ? (double)groupSamples[0].TotalScreenPixels : 0.0;
        for (int i = 0; i < n; i++)
        {
            handPts.Add(groupSamples[i].HandPointCount);
            preVirt.Add(groupSamples[i].VirtualPixelsPreProj);
            evalVirt.Add(groupSamples[i].EvalVirtualPixels);
            handPx.Add(groupSamples[i].ProjectedHandPixels);
            overlapPx.Add(groupSamples[i].DirectHandOverlapPixels);
            bgPx.Add(groupSamples[i].BackgroundPixels);
        }

        sb.AppendLine($"  [{headerTitle}] (N={n.ToString(CultureInfo.InvariantCulture)})");
        AddAndFormatMetric(sb, rows, scopeKey, "HandPointCount (3D手点群数)", "pts", handPts, 0.0);
        AddAndFormatMetric(sb, rows, scopeKey, "VirtualPixelsPreProj (投影前仮想画素)", "px", preVirt, screenPx);
        AddAndFormatMetric(sb, rows, scopeKey, "EvalVirtualPixels (P_virt: 判定対象)", "px", evalVirt, screenPx);
        AddAndFormatMetric(sb, rows, scopeKey, "ProjectedHandPixels (P_meas: 実測点群画素)", "px", handPx, screenPx);
        AddAndFormatMetric(sb, rows, scopeKey, "DirectHandOverlapPixels (手点群で直接置換)", "px", overlapPx, screenPx);
        AddAndFormatMetric(sb, rows, scopeKey, "BackgroundPixels (P_bg: 背景画素)", "px", bgPx, screenPx);
        sb.AppendLine();
    }

    private static PCDMetricSummary AddAndFormatMetric(
        StringBuilder sb,
        List<PCDSceneStatsSummaryRow> rows,
        string scope,
        string metric,
        string unit,
        List<double> values,
        double screenDenominator)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        PCDMetricSummary s = ComputeSummary(values);

        double pctMean = screenDenominator > 0.0 ? (s.Mean / screenDenominator) * 100.0 : 0.0;
        double pctMedian = screenDenominator > 0.0 ? (s.Median / screenDenominator) * 100.0 : 0.0;

        rows.Add(new PCDSceneStatsSummaryRow
        {
            Scope = scope,
            Metric = metric,
            Unit = unit,
            Stats = s,
            ScreenPercentMean = pctMean,
            ScreenPercentMedian = pctMedian
        });

        string occStr = screenDenominator > 0.0
            ? $" | 画面比(Mean/Med): {pctMean.ToString("F2", inv)}% / {pctMedian.ToString("F2", inv)}%"
            : string.Empty;

        sb.AppendLine(
            $"  - {metric,-52} " +
            $"Mean={s.Mean.ToString("N1", inv)} {unit}, " +
            $"Median={s.Median.ToString("N1", inv)} {unit}, " +
            $"SD={s.StdDev.ToString("N1", inv)}, " +
            $"P95/P99={s.P95.ToString("N1", inv)}/{s.P99.ToString("N1", inv)}, " +
            $"Min/Max={s.Min.ToString("N0", inv)}/{s.Max.ToString("N0", inv)}{occStr}");

        return s;
    }

    private static void AppendControllerSnapshot(StringBuilder sb)
    {
        var ctrl = PCDOcclusionPipelineController.Instance;
        if (ctrl == null)
        {
            sb.AppendLine("パイプライン設定   : (PCDOcclusionPipelineController 未取得)");
            return;
        }

        CultureInfo inv = CultureInfo.InvariantCulture;
        sb.AppendLine(
            $"パイプライン設定   : Mode={ctrl.evaluationMode}, TagSkip={ctrl.enableTagBasedOptimization}, " +
            $"TypeAwareDensity={ctrl.enableTypeAwareDensity}, SoftFade={ctrl.enableSoftOcclusionFade}, " +
            $"HoleFill={ctrl.holeFillingMethod}, Grid={ctrl.gridSize}, " +
            $"p'={ctrl.neighborhoodParam_p_prime.ToString("F2", inv)}, " +
            $"T_ave={ctrl.occlusionThreshold_T_ave.ToString("F2", inv)}, " +
            $"T_loc={ctrl.occlusionThreshold_T_loc.ToString("F2", inv)}");
    }

    private static string BuildSummaryCsv(IReadOnlyList<PCDSceneStatsSummaryRow> rows)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(2048);
        sb.AppendLine("Scope,Metric,Unit,Count,Mean,Median,StdDev,P95,P99,Min,Max,ScreenPercentMean,ScreenPercentMedian");
        for (int i = 0; i < rows.Count; i++)
        {
            PCDSceneStatsSummaryRow r = rows[i];
            PCDMetricSummary s = r.Stats;
            sb.AppendLine(string.Join(",",
                EscapeCsv(r.Scope),
                EscapeCsv(r.Metric),
                EscapeCsv(r.Unit),
                s.Count.ToString(inv),
                s.Mean.ToString("F4", inv),
                s.Median.ToString("F4", inv),
                s.StdDev.ToString("F4", inv),
                s.P95.ToString("F4", inv),
                s.P99.ToString("F4", inv),
                s.Min.ToString("F4", inv),
                s.Max.ToString("F4", inv),
                r.ScreenPercentMean.ToString("F4", inv),
                r.ScreenPercentMedian.ToString("F4", inv)));
        }
        return NormalizeCrlf(sb.ToString());
    }

    private static string BuildFramesCsv(IReadOnlyList<PCDSceneStatsSample> samples)
    {
        CultureInfo inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(samples.Count * 96 + 128);
        sb.AppendLine("FrameIndex,ElapsedSeconds,CameraName,ScreenWidth,ScreenHeight,HandPointCount,TotalInputPointCount,VirtualPixelsPreProj,EvalVirtualPixels,ProjectedHandPixels,DirectHandOverlapPixels,BackgroundPixels");
        for (int i = 0; i < samples.Count; i++)
        {
            PCDSceneStatsSample s = samples[i];
            sb.AppendLine(string.Join(",",
                s.FrameIndex.ToString(inv),
                s.ElapsedSeconds.ToString("F6", inv),
                EscapeCsv(s.CameraName),
                s.ScreenWidth.ToString(inv),
                s.ScreenHeight.ToString(inv),
                s.HandPointCount.ToString(inv),
                s.TotalInputPointCount.ToString(inv),
                s.VirtualPixelsPreProj.ToString(inv),
                s.EvalVirtualPixels.ToString(inv),
                s.ProjectedHandPixels.ToString(inv),
                s.DirectHandOverlapPixels.ToString(inv),
                s.BackgroundPixels.ToString(inv)));
        }
        return NormalizeCrlf(sb.ToString());
    }

    private static string Pct(double part, double total)
    {
        if (total <= 0.0) return "0.00%";
        return ((part / total) * 100.0).ToString("F2", CultureInfo.InvariantCulture) + "%";
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        return value;
    }

    private static string NormalizeCrlf(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
    }
}

