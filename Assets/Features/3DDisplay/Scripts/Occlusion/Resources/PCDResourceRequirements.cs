// =============================================================================
// PCDResourceRequirements.cs
// -----------------------------------------------------------------------------
// 現在の設定から「このフレームで必要となる任意テクスチャ群」を判定する値型。
// PCDResourcePool はこの判定結果に従って、デバッグ用マップやホールフィリング手法別の
// 作業バッファを確保・バインドする。
// =============================================================================

/// <summary>
/// フレームごとに必要となる任意リソースの判定結果。
/// </summary>
internal readonly struct PCDResourceRequirements
{
    /// <summary> デバッグ表示マップ（DebugDisplayMap）が必要か </summary>
    public readonly bool DebugDisplay;

    /// <summary> オクルージョンデバッグ記録（OcclusionValueMap / NeighborCountMap）が必要か </summary>
    public readonly bool OcclusionDebug;

    /// <summary> 統合深度マップの記録が必要か </summary>
    public readonly bool IntegratedDepth;

    /// <summary> 近傍サイズマップの記録が必要か </summary>
    public readonly bool NeighborhoodRecord;

    /// <summary> Pull-Push ホールフィリング用ピラミッドが必要か </summary>
    public readonly bool PullPush;

    /// <summary> モルフォロジーホールフィリング用バッファが必要か </summary>
    public readonly bool Morphology;

    /// <summary> 密度適応型 LUT 用のグリッド密度ビンマップが必要か </summary>
    public readonly bool DensityAdaptiveLut;

    /// <summary> フル解像度の近傍サイズマップが必要か（勾配補正またはデバッグ記録時） </summary>
    public readonly bool FullResNeighborhood;

    /// <summary> 独立した OcclusionResultMap が必要か（In-place 不可時） </summary>
    public readonly bool SeparateOcclusionResult;

    /// <summary> 独立した FinalImage が必要か（ホールフィリング有効時） </summary>
    public readonly bool FinalImage;

    private PCDResourceRequirements(bool debugDisplay, bool occlusionDebug, bool integratedDepth,
        bool neighborhoodRecord, bool pullPush, bool morphology, bool densityAdaptiveLut,
        bool fullResNeighborhood, bool separateOcclusionResult, bool finalImage)
    {
        DebugDisplay = debugDisplay;
        OcclusionDebug = occlusionDebug;
        IntegratedDepth = integratedDepth;
        NeighborhoodRecord = neighborhoodRecord;
        PullPush = pullPush;
        Morphology = morphology;
        DensityAdaptiveLut = densityAdaptiveLut;
        FullResNeighborhood = fullResNeighborhood;
        SeparateOcclusionResult = separateOcclusionResult;
        FinalImage = finalImage;
    }

    /// <summary>
    /// Occlusion 結果を ColorMap へ In-place 書き込みできる設定かどうかを判定します。
    /// </summary>
    public static bool CanUseInPlaceOcclusion(in PCDRendererFeature.PCDRenderSettings s)
    {
        bool noHoleFilling = s.holeFillingMethod == PCDRendererFeature.PCD_HoleFillingMethod.None;
        bool isLutMode = s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.RotationLUT36
                      || s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.PatternLUT256;
        bool hasSoftFade = !isLutMode && s.enableSoftOcclusionFade && s.occlusionFadeWidth > 1e-4f;
        return noHoleFilling && !hasSoftFade;
    }

    /// <summary>
    /// レンダー設定から必要リソースを判定する。
    /// 判定条件は各ステージ（PCDOcclusionStage / PCDPostProcessStage / PCDBlitPassBuilder）の分岐と一致させること。
    /// </summary>
    public static PCDResourceRequirements FromSettings(in PCDRendererFeature.PCDRenderSettings s)
    {
        bool debugDisplay = s.enablePixelTagMap || s.enableOcclusionMap
            || (s.debugPatternId >= 0 && s.debugPatternId < 256)
            || (s.debugSectorId >= 0 && s.debugSectorId <= 11);

        // SICESI セクターマスク収集中は NeighborCountMap を外部から読み戻すため常に有効化する
        bool isSectorMaskSweep = OPE.OPE_SectorMaskCollector.IsCollectingActive;

        bool occlusionDebug = debugDisplay
            || s.recordOcclusionDebugMap || s.recordPixelTagMap || s.recordNeighborCountMap
            || isSectorMaskSweep;

        var method = s.holeFillingMethod;
        bool pullPush = method == PCDRendererFeature.PCD_HoleFillingMethod.PullPush;
        bool morphology = method == PCDRendererFeature.PCD_HoleFillingMethod.Morphology_OC
                       || method == PCDRendererFeature.PCD_HoleFillingMethod.Morphology_CO;

        bool densityAdaptiveLut = s.useDensityAdaptiveLut
            && (s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.RotationLUT36
                || s.evaluationMode == PCDRendererFeature.PCD_OcclusionEvaluationMode.PatternLUT256);

        bool fullResNeighborhood = s.enableGradientCorrection || s.recordNeighborhoodMap;
        bool separateOcclusionResult = !CanUseInPlaceOcclusion(s);
        bool finalImage = method != PCDRendererFeature.PCD_HoleFillingMethod.None;

        return new PCDResourceRequirements(
            debugDisplay,
            occlusionDebug,
            s.recordIntegratedDepthMap,
            s.recordNeighborhoodMap,
            pullPush,
            morphology,
            densityAdaptiveLut,
            fullResNeighborhood,
            separateOcclusionResult,
            finalImage);
    }

    /// <summary> すべてのリソースを必要とする安全フォールバック </summary>
    public static PCDResourceRequirements All => new PCDResourceRequirements(true, true, true, true, true, true, true, true, true, true);
}
